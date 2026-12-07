import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ActivatedRoute } from '@angular/router';
import { startWith } from 'rxjs';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { toIsoDate } from '../../../core/dates';
import { failureText, saveDownload } from '../../../core/forms';
import { ErrorPopup } from '../../../shared/error-popup';
import { LeaveRegisterFilters } from '../leave-register/leave-register.models';
import {
  LEAVE_REPORTS,
  LeaveReport,
  LeaveReportDefinition,
  LeaveReportKey,
  LeaveReportQuery,
  ReportCell,
  ReportColumn,
} from './leave-reports.models';
import { LeaveReportsService } from './leave-reports.service';

/**
 * Reports › Leave Reports: one page for the five V3 reports (the route's data.report says which). The API returns the
 * report as columns and rows; the page shows it, prints it (the browser saves it as PDF) or exports it to Excel.
 */
@Component({
  selector: 'app-leave-report-page',
  imports: [DatePipe, DecimalPipe, ErrorPopup, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule, ReactiveFormsModule],
  templateUrl: './leave-report-page.html',
  styleUrl: './leave-report-page.scss',
})
export class LeaveReportPage {
  private readonly service = inject(LeaveReportsService);
  private readonly auth = inject(LeaveAuthService);

  protected readonly definition: LeaveReportDefinition =
    LEAVE_REPORTS[(inject(ActivatedRoute).snapshot.data['report'] as LeaveReportKey | undefined) ?? 'leave-taken'];

  protected readonly filters = signal<LeaveRegisterFilters | null>(null);
  protected readonly report = signal<LeaveReport | null>(null);
  protected readonly busy = signal<'run' | 'export' | null>(null);
  /** The filters could not be loaded: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** Viewing or exporting failed or was refused: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Report not produced');

  protected readonly statuses = [
    { value: 'pending', label: 'Pending approval' },
    { value: 'approved', label: 'Approved' },
    { value: 'declined', label: 'Declined' },
    { value: 'cancelled', label: 'Cancelled' },
  ];

  protected readonly form = new FormGroup({
    from: new FormControl<Date | null>(this.definition.dates === 'range' ? firstOfMonth() : null),
    to: new FormControl<Date | null>(this.definition.dates === 'range' ? lastOfMonth() : today(), Validators.required),
    search: new FormControl('', { nonNullable: true }),
    departmentId: new FormControl<number | null>(null),
    divisionId: new FormControl<number | null>(null),
    cycleId: new FormControl<number | null>(null),
    leaveSchemeId: new FormControl<number | null>(null),
    leaveTypeId: new FormControl<number | null>(null),
    status: new FormControl<string | null>(null),
  });

  private readonly department = toSignal(
    this.form.controls.departmentId.valueChanges.pipe(startWith(this.form.controls.departmentId.value)),
  );

  protected readonly divisions = computed(() => {
    const department = this.department();
    return (this.filters()?.divisions ?? []).filter((d) => department === null || department === undefined || d.departmentId === department);
  });

  protected readonly userName = computed(() => this.auth.user()?.displayName ?? '');

  constructor() {
    this.service.filters().subscribe({
      next: (filters) => this.filters.set(filters),
      error: (error: HttpErrorResponse) => this.loadError.set(`The filters could not be loaded: ${failureText(error)}`),
    });
    this.form.controls.departmentId.valueChanges.subscribe(() => this.form.controls.divisionId.setValue(null));
  }

  protected run(): void {
    const query = this.query('Report not produced');
    if (!query) {
      return;
    }
    this.busy.set('run');
    this.error.set(null);
    this.service.run(this.definition.key, query).subscribe({
      next: (report) => {
        this.report.set(report);
        this.busy.set(null);
      },
      error: (error: HttpErrorResponse) => {
        this.fail('Report not produced', `The report could not be produced: ${failureText(error)}`);
        this.busy.set(null);
      },
    });
  }

  protected exportExcel(): void {
    const query = this.query('Export failed');
    if (!query) {
      return;
    }
    this.busy.set('export');
    this.error.set(null);
    this.service.export(this.definition.key, query).subscribe({
      next: (response) => {
        saveDownload(response.body!, response.headers.get('Content-Disposition'), `${this.definition.key}.xlsx`);
        this.busy.set(null);
      },
      error: (error: HttpErrorResponse) => {
        this.fail('Export failed', `The Excel file could not be created: ${failureText(error)}`);
        this.busy.set(null);
      },
    });
  }

  protected print(): void {
    window.print();
  }

  protected cell(row: Record<string, ReportCell>, column: ReportColumn): ReportCell {
    return row[column.key] ?? null;
  }

  protected isNegative(value: ReportCell): boolean {
    return typeof value === 'number' && value < 0;
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  /** The query for the filters, or null (with the reason in a pop-up titled `title`) when the dates are not valid. */
  private query(title: string): LeaveReportQuery | null {
    this.form.markAllAsTouched();
    const value = this.form.getRawValue();
    if (this.definition.dates === 'asAt') {
      if (!value.to) {
        this.fail(title, 'Choose the As at Date.');
        return null;
      }
    } else {
      if (!value.from || !value.to) {
        this.fail(title, `Choose the ${this.definition.fromLabel} and the ${this.definition.toLabel}.`);
        return null;
      }
      if (value.to < value.from) {
        this.fail(title, `The ${this.definition.toLabel} must be on or after the ${this.definition.fromLabel}.`);
        return null;
      }
    }
    return {
      from: this.definition.dates === 'range' && value.from ? toIsoDate(value.from) : null,
      to: toIsoDate(value.to!),
      search: value.search,
      departmentId: value.departmentId,
      divisionId: value.divisionId,
      cycleId: value.cycleId,
      leaveSchemeId: value.leaveSchemeId,
      leaveTypeId: value.leaveTypeId,
      status: this.definition.statusFilter ? value.status : null,
    };
  }
}

function today(): Date {
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), now.getDate());
}

function firstOfMonth(): Date {
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), 1);
}

function lastOfMonth(): Date {
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth() + 1, 0);
}
