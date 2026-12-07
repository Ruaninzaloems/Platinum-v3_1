import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { startWith } from 'rxjs';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { toIsoDate } from '../../../core/dates';
import { failureText, saveDownload } from '../../../core/forms';
import { ErrorPopup } from '../../../shared/error-popup';
import {
  LeaveRegisterFilters,
  LeaveRegisterQuery,
  LeaveRegisterReport,
  RegisterLeaveType,
} from './leave-register.models';
import { LeaveRegisterService } from './leave-register.service';

/**
 * Reports › Leave Register: per employee and Leave Type, the balance brought forward to the From Date, every approved
 * movement in the range and the closing balance. Leave crossing either date counts only its days inside the range.
 * Shown on screen, printed (the browser saves it as PDF) or exported to Excel.
 */
@Component({
  selector: 'app-leave-register',
  imports: [DatePipe, DecimalPipe, ErrorPopup, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule, ReactiveFormsModule],
  templateUrl: './leave-register.html',
  styleUrl: './leave-register.scss',
})
export class LeaveRegisterPage {
  private readonly service = inject(LeaveRegisterService);
  private readonly auth = inject(LeaveAuthService);

  protected readonly filters = signal<LeaveRegisterFilters | null>(null);
  protected readonly report = signal<LeaveRegisterReport | null>(null);
  protected readonly busy = signal<'run' | 'export' | null>(null);
  /** The filters could not be loaded: shown in place. */
  protected readonly loadError = signal<string | null>(null);
  /** Viewing or exporting failed or was refused: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Register not produced');

  protected readonly form = new FormGroup({
    from: new FormControl<Date | null>(firstOfMonth(), Validators.required),
    to: new FormControl<Date | null>(lastOfMonth(), Validators.required),
    search: new FormControl('', { nonNullable: true }),
    departmentId: new FormControl<number | null>(null),
    divisionId: new FormControl<number | null>(null),
    cycleId: new FormControl<number | null>(null),
    leaveSchemeId: new FormControl<number | null>(null),
    leaveTypeId: new FormControl<number | null>(null),
  });

  private readonly department = toSignal(
    this.form.controls.departmentId.valueChanges.pipe(startWith(this.form.controls.departmentId.value)),
  );

  protected readonly divisions = computed(() => {
    const department = this.department();
    return (this.filters()?.divisions ?? []).filter((d) => department === null || department === undefined || d.departmentId === department);
  });

  protected readonly userName = computed(() => {
    const user = this.auth.user();
    return user?.displayName ?? '';
  });

  constructor() {
    this.service.filters().subscribe({
      next: (filters) => this.filters.set(filters),
      error: (error: HttpErrorResponse) => this.loadError.set(`The filters could not be loaded: ${failureText(error)}`),
    });
    this.form.controls.departmentId.valueChanges.subscribe(() => this.form.controls.divisionId.setValue(null));
  }

  protected run(): void {
    const query = this.query('Register not produced');
    if (!query) {
      return;
    }
    this.busy.set('run');
    this.error.set(null);
    this.service.run(query).subscribe({
      next: (report) => {
        this.report.set(report);
        this.busy.set(null);
      },
      error: (error: HttpErrorResponse) => {
        this.fail('Register not produced', `The register could not be produced: ${failureText(error)}`);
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
    this.service.export(query).subscribe({
      next: (response) => {
        saveDownload(response.body!, response.headers.get('Content-Disposition'), 'leave-register.xlsx');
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

  /** A type with several deduction priorities shows each rule with its own subtotal. */
  protected multiRule(type: RegisterLeaveType): boolean {
    return type.rules.length > 1;
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  /** The query for the filters, or null (with the reason in a pop-up titled `title`) when the dates are not valid. */
  private query(title: string): LeaveRegisterQuery | null {
    this.form.markAllAsTouched();
    const value = this.form.getRawValue();
    if (!value.from || !value.to) {
      this.fail(title, 'Choose the From Date and the To Date.');
      return null;
    }
    if (value.to < value.from) {
      this.fail(title, 'The To Date must be on or after the From Date.');
      return null;
    }
    return {
      from: toIsoDate(value.from),
      to: toIsoDate(value.to),
      search: value.search,
      departmentId: value.departmentId,
      divisionId: value.divisionId,
      cycleId: value.cycleId,
      leaveSchemeId: value.leaveSchemeId,
      leaveTypeId: value.leaveTypeId,
    };
  }
}

function firstOfMonth(): Date {
  const today = new Date();
  return new Date(today.getFullYear(), today.getMonth(), 1);
}

function lastOfMonth(): Date {
  const today = new Date();
  return new Date(today.getFullYear(), today.getMonth() + 1, 0);
}
