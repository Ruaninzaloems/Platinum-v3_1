import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

import { saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { Termination, TerminationOutcome, TerminationService } from './accrual-runs.service';

const OUTCOMES: Record<TerminationOutcome, string> = {
  Encashed: 'Encashed',
  Forfeited: 'Forfeited',
  WrittenOff: 'Written off',
};

/**
 * Accrual Runs › Terminations: the balances of employees terminated in EMS (Payroll_Employee end date), closed the day
 * after the last day employed. A positive balance is encashed (Leave Types with Encash on Termination) or forfeited;
 * a negative balance is written off. Recalculated on every pass, so late leave or an end date EMS corrects or clears
 * corrects them; the background worker runs a pass after it processes accrual runs.
 */
@Component({
  selector: 'app-terminations',
  imports: [DecimalPipe, ErrorPopup, MatIconModule],
  templateUrl: './terminations.html',
  styleUrl: '../employee-schemes/employee-scheme-import.scss',
  styles: '.filters { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin-bottom: 10px; } .filters input { max-width: 260px; }',
})
export class TerminationsSection {
  private readonly service = inject(TerminationService);
  private readonly dialog = inject(MatDialog);

  /** AccrualProcessing:Enabled: the worker closes terminated employees' balances automatically. */
  readonly workerEnabled = input(false);

  protected readonly current = signal<Termination[] | null>(null);
  protected readonly previewed = signal<Termination[] | null>(null);
  protected readonly busy = signal<'preview' | 'process' | null>(null);
  /** The terminations could not be loaded: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Not processed');
  protected readonly notice = signal<string | null>(null);
  protected readonly search = signal('');

  protected readonly rows = computed(() => {
    const text = this.search().trim().toLowerCase();
    return (this.previewed() ?? this.current() ?? []).filter(
      (row) =>
        !text ||
        row.employeeName.toLowerCase().includes(text) ||
        (row.empCode ?? '').toLowerCase().includes(text) ||
        (row.leaveType ?? '').toLowerCase().includes(text),
    );
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.service.list().subscribe({
      next: (rows) => {
        this.loadError.set(null);
        this.current.set(rows);
      },
      error: (error: HttpErrorResponse) => {
        this.current.set([]);
        this.loadError.set(this.messageOf(error, 'terminations'));
      },
    });
  }

  protected preview(): void {
    this.busy.set('preview');
    this.error.set(null);
    this.notice.set(null);
    this.service.preview().subscribe({
      next: (rows) => {
        this.busy.set(null);
        this.previewed.set(rows);
        this.search.set('');
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.fail('Preview failed', this.messageOf(error, 'preview'));
      },
    });
  }

  protected closePreview(): void {
    this.previewed.set(null);
    this.search.set('');
  }

  protected process(): void {
    confirmAction(this.dialog, {
      title: 'Close terminated employees’ leave',
      message:
        'Encash, forfeit or write off the leave balances of every employee terminated in EMS now? ' +
        'They are recalculated on every pass, so leave captured later or an end date corrected in EMS still corrects them.',
      confirmLabel: 'Process now',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.busy.set('process');
      this.error.set(null);
      this.notice.set(null);
      this.service.process().subscribe({
        next: (result) => {
          this.busy.set(null);
          this.previewed.set(null);
          this.notice.set(
            result.changed === 0 && result.failed === 0
              ? 'Every terminated employee’s leave is already closed.'
              : `${this.plural(result.changed, 'termination line')} posted for ${this.plural(result.employees, 'employee')}.`,
          );
          if (result.failed > 0) {
            this.fail('Not all processed', `${this.plural(result.failed, 'employee')} failed: ${result.failures.join('; ')}`);
          }
          this.load();
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.fail('Not processed', this.messageOf(error, 'terminations'));
        },
      });
    });
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected outcome(row: Termination): string {
    return row.removed ? 'Reversed' : OUTCOMES[row.outcome];
  }

  protected unit(row: Termination): string {
    return row.balanceUnit === 'Hours' ? 'hours' : 'days';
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
