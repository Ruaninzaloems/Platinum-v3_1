import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

import { saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { CycleEnd, CycleEndService } from './accrual-runs.service';

/**
 * Accrual Runs › Cycle Ends: leave cycles closed for rules that forfeit unused leave. At a cycle end the balance is
 * carried forward (from the Carry Forward Balance Threshold, up to Maximum Carry Forward) or forfeited; carried units
 * not used within the expiry period are forfeited too. Cycle ends are recalculated on every pass, so late leave
 * corrects them; the background worker runs a pass before it processes accrual runs.
 */
@Component({
  selector: 'app-cycle-ends',
  imports: [DecimalPipe, ErrorPopup, MatIconModule],
  templateUrl: './cycle-ends.html',
  styleUrl: '../employee-schemes/employee-scheme-import.scss',
  styles: '.filters { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin-bottom: 10px; } .filters input { max-width: 260px; }',
})
export class CycleEndsSection {
  private readonly service = inject(CycleEndService);
  private readonly dialog = inject(MatDialog);

  /** AccrualProcessing:Enabled: the worker closes cycles automatically. */
  readonly workerEnabled = input(false);

  protected readonly current = signal<CycleEnd[] | null>(null);
  protected readonly previewed = signal<CycleEnd[] | null>(null);
  protected readonly busy = signal<'preview' | 'process' | null>(null);
  /** The cycle ends could not be loaded: shown in place. */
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
        this.loadError.set(this.messageOf(error, 'cycle ends'));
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
      title: 'Close leave cycles',
      message:
        'Post the carry forward, forfeit and expiry of every leave cycle that has ended now? ' +
        'Cycle ends are recalculated on every pass, so leave captured later for an old cycle still corrects them.',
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
              ? 'Every leave cycle that has ended is already closed.'
              : `${this.plural(result.changed, 'cycle end')} posted for ${this.plural(result.employees, 'employee')}.`,
          );
          if (result.failed > 0) {
            this.fail('Not all processed', `${this.plural(result.failed, 'employee')} failed: ${result.failures.join('; ')}`);
          }
          this.load();
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.fail('Not processed', this.messageOf(error, 'cycle ends'));
        },
      });
    });
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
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

  /** The carry-forward rule the line was closed with, e.g. "carry max 5 from a balance of 10, expires after 60 days". */
  protected settings(row: CycleEnd): string {
    if (!row.allowCarryForward) {
      return 'No carry forward';
    }
    const parts = [row.maxCarryForward === null ? 'Carry everything' : `Carry max ${row.maxCarryForward}`];
    if (row.carryForwardBalanceThreshold) {
      parts.push(`from a balance of ${row.carryForwardBalanceThreshold}`);
    }
    if (row.carryForwardExpiryDays) {
      parts.push(`expires after ${row.carryForwardExpiryDays} days`);
    }
    return parts.join(', ');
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
