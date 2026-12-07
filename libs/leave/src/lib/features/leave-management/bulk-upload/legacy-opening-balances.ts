import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { RouterLink } from '@angular/router';

import { failureText, saveDownload } from '../../../core/forms';
import { OperationProgressService } from '../../../core/operation-progress';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { OperationProgressPanel } from '../../../shared/operation-progress-panel';
import {
  LegacyOpeningBalancesService,
  NegativeChoice,
  NegativeDecision,
  OpeningBalancePreview,
  OpeningBalanceResult,
  OpeningBalanceRow,
} from './legacy-opening-balances.service';

type Filter = 'all' | 'ready' | 'decision' | 'leftOut' | 'notConverted' | 'differs';

/** Rows shown at once; search, filter or export for the rest. */
const PAGE = 500;

const key = (employeeId: number, legacyLeaveTypeId: number) => `${employeeId}:${legacyLeaveTypeId}`;

/**
 * Leave Management › Bulk Upload › Legacy opening balances: every current employee's legacy balance per leave type at
 * the close of the day before the Leave Start Date (calculated like the legacy Leave Register), mapped to the converted
 * deduction priorities. HR decides on negative balances. Convert loads the ready balances as ONE opening-balance bulk
 * upload batch, submitted for approval like any bulk upload.
 */
@Component({
  selector: 'app-legacy-opening-balances',
  imports: [DatePipe, DecimalPipe, ErrorPopup, MatIconModule, OperationProgressPanel, RouterLink],
  templateUrl: './legacy-opening-balances.html',
  styleUrl: './legacy-opening-balances.scss',
})
export class LegacyOpeningBalances {
  private readonly service = inject(LegacyOpeningBalancesService);
  private readonly dialog = inject(MatDialog);
  private readonly operations = inject(OperationProgressService);

  /** The running load, while it runs: its progress is shown. */
  protected readonly operationId = signal<string | null>(null);

  protected readonly preview = signal<OpeningBalancePreview | null>(null);
  protected readonly busy = signal<'check' | 'convert' | 'export' | null>(null);
  /** The balances could not be checked when the section opened: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Not loaded');
  protected readonly result = signal<OpeningBalanceResult | null>(null);
  protected readonly filter = signal<Filter>('all');
  protected readonly search = signal('');

  /** HR's choices on negative balances, as edited; the preview reflects {@link applied}. */
  protected readonly decisions = signal<ReadonlyMap<string, NegativeDecision>>(new Map());
  private readonly applied = signal<ReadonlyMap<string, NegativeDecision>>(new Map());

  /** Choices changed since the last check: they must be checked before converting. */
  protected readonly dirty = computed(() => !sameChoices(this.decisions(), this.applied()));

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const filter = this.filter();
    return (this.preview()?.rows ?? []).filter((row) => {
      const matches =
        filter === 'all' ||
        (filter === 'ready' && row.status === 'Ready') ||
        (filter === 'decision' && row.status === 'NeedsDecision') ||
        (filter === 'leftOut' && row.status === 'LeftOut') ||
        (filter === 'notConverted' && row.status === 'NotConverted') ||
        (filter === 'differs' && row.differs);
      return (
        matches &&
        (!term ||
          row.fullName.toLowerCase().includes(term) ||
          row.employeeNumber.includes(term) ||
          row.legacyLeaveType.toLowerCase().includes(term) ||
          (row.leaveType ?? '').toLowerCase().includes(term))
      );
    });
  });

  protected readonly shown = computed(() => this.filtered().slice(0, PAGE));

  constructor() {
    this.check();
  }

  protected check(): void {
    const choices = this.decisions();
    this.busy.set('check');
    this.error.set(null);
    this.service.preview(this.choices(choices)).subscribe({
      next: (preview) => {
        this.busy.set(null);
        this.loadError.set(null);
        this.preview.set(preview);
        this.applied.set(choices);
        if (preview.needsDecision > 0 && this.filter() === 'all' && !this.result()) {
          this.filter.set('decision');
        }
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        const message = `The balances could not be checked: ${failureText(error)}`;
        if (this.preview()) {
          this.fail('Check failed', message); // a re-check from the results: the user is working lower down
        } else {
          this.loadError.set(message); // nothing to show yet: the section did not load
        }
      },
    });
  }

  /** A negative balance: HR loads it, leaves it out, or has not decided. */
  protected decide(row: OpeningBalanceRow, event: Event): void {
    const decision = (event.target as HTMLSelectElement).value as NegativeDecision;
    this.decisions.update((current) => {
      const next = new Map(current);
      if (decision === 'None') {
        next.delete(key(row.employeeId, row.legacyLeaveTypeId));
      } else {
        next.set(key(row.employeeId, row.legacyLeaveTypeId), decision);
      }
      return next;
    });
  }

  protected decisionOf(row: OpeningBalanceRow): NegativeDecision {
    return this.decisions().get(key(row.employeeId, row.legacyLeaveTypeId)) ?? 'None';
  }

  protected convert(): void {
    const preview = this.preview();
    if (!preview || preview.ready === 0 || this.dirty() || preview.loadBlocker) {
      return;
    }

    confirmAction(this.dialog, {
      title: 'Load the legacy opening balances',
      message:
        `Load ${this.plural(preview.ready, 'opening balance')} (${this.days(preview.readyUnits)}) as one bulk upload batch and submit ` +
        'it for approval? ' +
        (preview.needsDecision ? `${this.plural(preview.needsDecision, 'negative balance')} without a decision will not be loaded. ` : '') +
        'Everything is checked again; if anything changed, nothing is loaded.',
      confirmLabel: 'Load balances',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }

      this.busy.set('convert');
      this.error.set(null);
      const choices = this.applied();
      const operationId = this.operations.newId();
      this.operationId.set(operationId);
      this.service.convert(preview.token, this.choices(choices), operationId).subscribe({
        next: (result) => {
          this.busy.set(null);
          this.operationId.set(null);
          this.result.set(result);
          this.filter.set('all');
          this.check(); // what is left: balances not loaded now show why
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.operationId.set(null);
          if (error.status === 409 && error.error?.preview) {
            this.preview.set(error.error.preview as OpeningBalancePreview); // the re-checked results
          }
          this.fail('Not loaded', `Nothing was loaded: ${failureText(error)}`);
        },
      });
    });
  }

  protected exportExcel(): void {
    const filter = this.filter();
    this.busy.set('export');
    this.error.set(null);
    this.service
      .export(this.choices(this.applied()), filter === 'all' || filter === 'differs' ? undefined : filter)
      .subscribe({
        next: (response) => {
          this.busy.set(null);
          saveDownload(response.body!, response.headers.get('Content-Disposition'), 'legacy-opening-balances.xlsx');
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.fail('Export failed', `The Excel file could not be created: ${failureText(error)}`);
        },
      });
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  protected setFilter(filter: Filter): void {
    this.filter.set(filter);
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected statusText(row: OpeningBalanceRow): string {
    switch (row.status) {
      case 'Ready':
        return 'Ready';
      case 'NeedsDecision':
        return 'Needs decision';
      case 'LeftOut':
        return 'Left out';
      default:
        return 'Not converted';
    }
  }

  protected statusClass(row: OpeningBalanceRow): string {
    switch (row.status) {
      case 'Ready':
        return 'status-active';
      case 'NeedsDecision':
        return 'status-pending';
      case 'LeftOut':
        return 'status-draft';
      default:
        return 'status-rejected';
    }
  }

  protected days(value: number): string {
    const text = Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0$/, '');
    return `${text} ${Math.abs(value) === 1 ? 'day' : 'days'}`;
  }

  protected plural(count: number, noun: string): string {
    return `${count} ${noun}${count === 1 ? '' : 's'}`;
  }

  protected readonly pageSize = PAGE;

  private choices(map: ReadonlyMap<string, NegativeDecision>): NegativeChoice[] {
    return [...map.entries()].map(([id, decision]) => {
      const [employeeId, legacyLeaveTypeId] = id.split(':').map(Number);
      return { employeeId, legacyLeaveTypeId, decision };
    });
  }
}

function sameChoices(a: ReadonlyMap<string, NegativeDecision>, b: ReadonlyMap<string, NegativeDecision>): boolean {
  return a.size === b.size && [...a].every(([id, decision]) => b.get(id) === decision);
}
