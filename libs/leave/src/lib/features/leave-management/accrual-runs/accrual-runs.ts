import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

import { saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import {
  AccrualLine,
  AccrualOutcome,
  AccrualRun,
  AccrualRunService,
  AccrualRunStatus,
  KIND_LABELS,
  OUTCOME_LABELS,
  RUN_STATUS_LABELS,
} from './accrual-runs.service';
import { CycleEndsSection } from './cycle-ends';
import { TerminationsSection } from './terminations';

/** The lines on show: a stored run's lines, or a preview of what processing would post now. */
interface ShownLines {
  run: AccrualRun;
  lines: AccrualLine[];
  preview: boolean;
  employeeCount: number | null;
}

/**
 * Leave Management › Accrual Runs: one run per EMS final payroll run (Normal mode) of a pay period ending on or after
 * the Leave Start Date. Processing a run posts the employees' accruals to the ledger, dated at the period end. Runs of
 * a payroll cycle are processed in period order; the background worker does the same automatically when it is on.
 */
@Component({
  selector: 'app-accrual-runs',
  imports: [CycleEndsSection, DatePipe, DecimalPipe, ErrorPopup, MatIconModule, TerminationsSection],
  templateUrl: './accrual-runs.html',
  styleUrl: '../employee-schemes/employee-scheme-import.scss',
  styles: '.filters { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin-bottom: 10px; } .filters input { max-width: 260px; } .run-row { cursor: pointer; } .run-row.selected td { background: #eef2ff; }',
})
export class AccrualRunsPage {
  private readonly service = inject(AccrualRunService);
  private readonly dialog = inject(MatDialog);

  protected readonly statusLabels = RUN_STATUS_LABELS;
  protected readonly outcomeLabels = OUTCOME_LABELS;
  protected readonly kindLabels = KIND_LABELS;
  protected readonly outcomes: AccrualOutcome[] = ['Posted', 'Capped', 'Skipped', 'Failed'];

  protected readonly runs = signal<AccrualRun[] | null>(null);
  protected readonly workerEnabled = signal(false);
  protected readonly shown = signal<ShownLines | null>(null);
  protected readonly busy = signal<'detect' | 'lines' | 'preview' | 'process' | null>(null);
  /** The runs could not be loaded: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Not processed');
  protected readonly notice = signal<string | null>(null);
  protected readonly outcome = signal<AccrualOutcome | ''>('');
  protected readonly search = signal('');

  protected readonly lines = computed(() => {
    const shown = this.shown();
    if (!shown) {
      return [];
    }
    const outcome = this.outcome();
    const text = this.search().trim().toLowerCase();
    return shown.lines.filter(
      (line) =>
        (!outcome || line.outcome === outcome) &&
        (!text ||
          line.employeeName.toLowerCase().includes(text) ||
          (line.empCode ?? '').toLowerCase().includes(text) ||
          (line.leaveType ?? '').toLowerCase().includes(text)),
    );
  });

  /** Lines per outcome, for the summary badges. */
  protected readonly counts = computed(() => {
    const counts: Record<AccrualOutcome, number> = { Posted: 0, Capped: 0, Skipped: 0, Failed: 0 };
    for (const line of this.shown()?.lines ?? []) {
      counts[line.outcome]++;
    }
    return counts;
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.service.list().subscribe({
      next: (list) => {
        this.loadError.set(null);
        this.runs.set(list.runs);
        this.workerEnabled.set(list.workerEnabled);
      },
      error: (error: HttpErrorResponse) => {
        this.runs.set([]);
        this.loadError.set(this.messageOf(error, 'accrual runs'));
      },
    });
  }

  protected detect(): void {
    this.busy.set('detect');
    this.error.set(null);
    this.notice.set(null);
    this.service.detect().subscribe({
      next: ({ added }) => {
        this.busy.set(null);
        this.notice.set(added === 0 ? 'No new final payroll runs were found.' : `${this.plural(added, 'new final run')} found.`);
        this.load();
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.fail('Check failed', this.messageOf(error, 'final runs'));
      },
    });
  }

  protected open(run: AccrualRun): void {
    this.busy.set('lines');
    this.error.set(null);
    this.service.get(run.id).subscribe({
      next: (detail) => {
        this.busy.set(null);
        this.show({ run: detail.run, lines: detail.lines, preview: false, employeeCount: null });
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.fail('Not opened', this.messageOf(error, 'accrual run'));
      },
    });
  }

  protected preview(run: AccrualRun): void {
    this.busy.set('preview');
    this.error.set(null);
    this.notice.set(null);
    this.service.preview(run.id).subscribe({
      next: (preview) => {
        this.busy.set(null);
        this.show({ run: preview.run, lines: preview.lines, preview: true, employeeCount: preview.employeeCount });
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.fail('Preview failed', this.messageOf(error, 'preview'));
      },
    });
  }

  protected process(run: AccrualRun): void {
    confirmAction(this.dialog, {
      title: 'Process accrual run',
      message:
        `Post the accruals of the ${run.cycleName} final run for ${this.period(run)} to the employees' balances now? ` +
        'They are dated at the period end and cannot be undone; corrections are made with leave adjustments.',
      confirmLabel: 'Process now',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.busy.set('process');
      this.error.set(null);
      this.notice.set(null);
      this.service.process(run.id, run.version).subscribe({
        next: (processed) => {
          this.busy.set(null);
          this.notice.set(
            `${processed.cycleName} ${this.period(processed)}: ${this.statusLabels[processed.status].toLowerCase()}, ` +
              `${this.plural(processed.postedLineCount, 'accrual')} for ${this.plural(processed.employeeCount, 'employee')}.`,
          );
          this.load();
          this.open(processed);
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.fail('Not processed', this.messageOf(error, 'accrual run'));
          this.load();
        },
      });
    });
  }

  protected onOutcome(event: Event): void {
    this.outcome.set((event.target as HTMLSelectElement).value as AccrualOutcome | '');
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected statusClass(status: AccrualRunStatus): string {
    const classes: Record<AccrualRunStatus, string> = {
      Detected: 'status-pending',
      Processing: 'status-processing',
      Completed: 'status-completed',
      CompletedWithErrors: 'status-returned',
      Failed: 'status-failed',
    };
    return classes[status];
  }

  protected outcomeClass(outcome: AccrualOutcome): string {
    const classes: Record<AccrualOutcome, string> = {
      Posted: 'status-active',
      Capped: 'status-locked',
      Skipped: 'status-draft',
      Failed: 'status-failed',
    };
    return classes[outcome];
  }

  protected period(run: AccrualRun): string {
    return `${this.date(run.periodStart)} – ${this.date(run.periodEnd)}`;
  }

  protected date(value: string | null): string {
    if (!value) {
      return '—';
    }
    const [year, month, day] = value.slice(0, 10).split('-');
    return `${day}/${month}/${year}`;
  }

  protected plural(count: number, noun: string): string {
    return `${count} ${noun}${count === 1 ? '' : 's'}`;
  }

  private show(lines: ShownLines): void {
    this.shown.set(lines);
    this.outcome.set('');
    this.search.set('');
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  private messageOf(error: HttpErrorResponse, what: string): string {
    const errors = error.error?.errors as Record<string, string[]> | undefined;
    const first = errors ? Object.values(errors).flat()[0] : undefined;
    return first ?? (typeof error.error?.title === 'string' ? error.error.title : saveFailureMessage(error, what));
  }
}
