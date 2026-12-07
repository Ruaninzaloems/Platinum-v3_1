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
import { LegacyAssignmentPreview, LegacyAssignmentRow, formatIsoDate } from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

type Filter = 'all' | 'scheme' | 'notEntitled' | 'notConverted';

/**
 * Leave Management › Employee Leave Schemes › Convert from legacy: assigns employees the V2 scheme converted from their
 * legacy EMS scheme, or Not Entitled where no scheme exists for their Condition of Service (e.g. Councillors). Only
 * employees still employed and without a V2 assignment are included. The check only reads; Convert re-checks on the
 * server and saves every ready employee or none. It can be run again later for new employees.
 */
@Component({
  selector: 'app-employee-legacy-conversion',
  imports: [ErrorPopup, MatIconModule, OperationProgressPanel, RouterLink],
  templateUrl: './employee-legacy-conversion.html',
  styleUrls: ['./employee-scheme-import.scss', './employee-legacy-conversion.scss'],
})
export class EmployeeLegacyConversionPage {
  private readonly service = inject(EmployeeSchemesService);
  private readonly dialog = inject(MatDialog);
  private readonly operations = inject(OperationProgressService);

  /** The running conversion, while it runs: its progress is shown. */
  protected readonly operationId = signal<string | null>(null);

  protected readonly preview = signal<LegacyAssignmentPreview | null>(null);
  protected readonly busy = signal<'check' | 'convert' | 'export' | null>(null);
  /** The check failed when the page opened: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Not converted');
  protected readonly converted = signal<number | null>(null);
  protected readonly filter = signal<Filter>('all');
  protected readonly search = signal('');

  protected readonly ready = computed(() => {
    const preview = this.preview();
    return preview ? preview.readySchemes + preview.readyNotEntitled : 0;
  });

  /** Ready scheme assignments per scheme, largest first. */
  protected readonly bySchemes = computed(() => {
    const counts = new Map<string, number>();
    for (const row of this.preview()?.rows ?? []) {
      if (row.status === 'Ready' && row.assignmentType === 'Scheme' && row.leaveScheme) {
        counts.set(row.leaveScheme, (counts.get(row.leaveScheme) ?? 0) + 1);
      }
    }
    return [...counts.entries()].sort((a, b) => b[1] - a[1]).map(([scheme, count]) => ({ scheme, count }));
  });

  protected readonly rows = computed(() => {
    const term = this.search().trim().toLowerCase();
    return (this.preview()?.rows ?? []).filter((row) => {
      const matchesFilter =
        this.filter() === 'all' ||
        (this.filter() === 'notConverted' && row.status !== 'Ready') ||
        (this.filter() === 'scheme' && row.status === 'Ready' && row.assignmentType === 'Scheme') ||
        (this.filter() === 'notEntitled' && row.status === 'Ready' && row.assignmentType === 'NotEntitled');
      return (
        matchesFilter &&
        (!term || row.fullName.toLowerCase().includes(term) || row.employeeNumber.includes(term))
      );
    });
  });

  constructor() {
    this.check();
  }

  protected check(): void {
    this.busy.set('check');
    this.error.set(null);
    this.service.previewLegacyConversion().subscribe({
      next: (preview) => {
        this.busy.set(null);
        this.loadError.set(null);
        this.preview.set(preview);
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        const message = `The check could not be completed: ${failureText(error)}`;
        if (this.preview()) {
          this.fail('Check failed', message); // a re-check from the results: the user is working lower down
        } else {
          this.loadError.set(message); // nothing to show yet: the page did not load
        }
      },
    });
  }

  protected convert(): void {
    const preview = this.preview();
    if (!preview || this.ready() === 0) {
      return;
    }

    confirmAction(this.dialog, {
      title: 'Convert employees from legacy leave',
      message:
        `Create ${this.plural(preview.readySchemes, 'scheme assignment')} and ` +
        `${this.plural(preview.readyNotEntitled, 'Not Entitled decision')}? ` +
        (preview.notConverted ? `${this.plural(preview.notConverted, 'employee')} will not be converted. ` : '') +
        'Everything is checked again; if anything changed, nothing is saved.',
      confirmLabel: 'Convert',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }

      this.busy.set('convert');
      this.error.set(null);
      const operationId = this.operations.newId();
      this.operationId.set(operationId);
      this.service.convertLegacy(preview.token, operationId).subscribe({
        next: (result) => {
          this.busy.set(null);
          this.operationId.set(null);
          this.converted.set(result.converted);
          this.check(); // what is left (employees who could not be converted)
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.operationId.set(null);
          if (error.status === 409 && error.error?.preview) {
            this.preview.set(error.error.preview as LegacyAssignmentPreview); // the re-checked results
          }
          this.fail('Not converted', failureText(error));
        },
      });
    });
  }

  /** Downloads the check results shown by the current filter (the server checks again for the file). */
  protected exportExcel(): void {
    this.busy.set('export');
    this.error.set(null);
    const filter = this.filter();
    this.service.exportLegacyConversion(filter === 'all' ? undefined : filter).subscribe({
      next: (response) => {
        this.busy.set(null);
        saveDownload(response.body!, response.headers.get('Content-Disposition'), 'employee-legacy-conversion.xlsx');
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

  protected outcome(row: LegacyAssignmentRow): string {
    if (row.status !== 'Ready') {
      return 'Not converted';
    }

    return row.assignmentType === 'NotEntitled' ? 'Not Entitled' : (row.leaveScheme ?? '—');
  }

  protected statusClass(row: LegacyAssignmentRow): string {
    if (row.status !== 'Ready') {
      return 'status-rejected';
    }

    return row.assignmentType === 'NotEntitled' ? 'status-draft' : 'status-active';
  }

  protected date(iso: string | null): string {
    return iso ? formatIsoDate(iso) : '—';
  }

  protected plural(count: number, noun: string): string {
    return `${count} ${noun}${count === 1 ? '' : 's'}`;
  }
}
