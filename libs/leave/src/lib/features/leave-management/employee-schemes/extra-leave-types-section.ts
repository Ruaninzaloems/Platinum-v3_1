import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Observable } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, saveFailureMessage } from '../../../core/forms';
import { ErrorPopup } from '../../../shared/error-popup';
import { withImpactConfirmation } from '../../../shared/extras-impact';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from './cancel-assignment-dialog';
import {
  EmployeeAssignmentDetail,
  ExtraRow,
  ExtraValues,
  formatIsoDate,
} from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

const LABELS: Record<string, string> = {
  leaveTypeId: 'Leave Type',
  startDate: 'Start Date',
  endDate: 'End Date',
  reason: 'Reason',
  changeReason: 'Reason for the correction',
};

/**
 * Additional Leave Types of one employee (phase 3): every row with its status, adding, correcting and cancelling on
 * the pre-engine path. Dates the scheme provides are split off as Superseded after the user confirms the preview.
 */
@Component({
  selector: 'app-extra-leave-types-section',
  imports: [DatePipe, ErrorPopup, ReactiveFormsModule, MatDatepickerModule, MatIconModule],
  templateUrl: './extra-leave-types-section.html',
  styleUrl: './extra-leave-types-section.scss',
})
export class ExtraLeaveTypesSection {
  readonly detail = input.required<EmployeeAssignmentDetail>();
  /** True while the assignment editor is open or saving. */
  readonly locked = input(false);
  readonly changed = output<EmployeeAssignmentDetail>();

  private readonly service = inject(EmployeeSchemesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly editing = signal<{ row: ExtraRow | null } | null>(null);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);

  protected readonly form = this.fb.group({
    leaveTypeId: this.fb.control<number | null>(null, Validators.required),
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null),
    reason: ['', [Validators.required, Validators.maxLength(500)]],
    changeReason: ['', Validators.maxLength(500)],
  });

  /** Leave Types the employee may get as an extra (not limited to another gender, not ended). */
  protected readonly options = computed(() =>
    this.detail().leaveTypeOptions.filter((o) => o.appliesToEmployee),
  );

  protected readonly canChange = computed(
    () => this.detail().directChangesAllowed && !this.locked() && !this.editing() && !this.saving(),
  );

  protected startCreate(): void {
    this.reset();
    this.form.reset({
      leaveTypeId: null,
      startDate: null,
      endDate: null,
      reason: '',
      changeReason: '',
    });
    this.form.controls.leaveTypeId.enable();
    this.editing.set({ row: null });
  }

  protected startCorrect(row: ExtraRow): void {
    this.reset();
    this.form.reset({
      leaveTypeId: row.leaveTypeId,
      startDate: fromIsoDate(row.startDate),
      endDate: row.endDate ? fromIsoDate(row.endDate) : null,
      reason: row.reason,
      changeReason: '',
    });
    this.form.controls.leaveTypeId.disable(); // fixed: cancel and add a new one instead
    this.editing.set({ row });
  }

  protected close(): void {
    this.editing.set(null);
    this.reset();
  }

  protected errorFor(field: keyof typeof LABELS): string | null {
    const control = this.form.get(field);
    return control ? controlError(control, LABELS[field]) : null;
  }

  protected submit(): void {
    const editing = this.editing();
    if (!editing) {
      return;
    }
    this.reset();
    const value = this.form.getRawValue();
    if (editing.row && !value.changeReason.trim()) {
      this.form.controls.changeReason.setErrors({ required: true });
    }
    if (value.startDate && value.endDate && value.endDate < value.startDate) {
      this.form.controls.endDate.setErrors({ message: 'End Date cannot be before Start Date.' });
    }
    if (!value.reason.trim()) {
      this.form.controls.reason.setErrors({ required: true });
    }
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const values: ExtraValues = {
      leaveTypeId: value.leaveTypeId,
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      endDate: value.endDate ? toIsoDate(value.endDate) : null,
      reason: value.reason.trim(),
    };
    const employeeId = this.detail().employee.id;
    const row = editing.row;
    this.save(
      withImpactConfirmation(this.dialog, (confirmation) =>
        row
          ? this.service.correctExtra(employeeId, row.id, {
              ...values,
              version: row.version,
              changeReason: value.changeReason.trim(),
              confirmation,
            })
          : this.service.createExtra(employeeId, { ...values, confirmation }),
      ),
      row
        ? 'Additional Leave Type Corrected Successfully.'
        : 'Additional Leave Type Saved Successfully.',
    );
  }

  protected cancelExtra(row: ExtraRow): void {
    this.dialog
      .open<CancelAssignmentDialog, CancelAssignmentDialogData, string>(CancelAssignmentDialog, {
        data: { label: this.describe(row), noun: 'additional Leave Type' },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((reason) => {
        if (reason) {
          this.save(
            this.service.cancelExtra(this.detail().employee.id, row.id, row.version, reason),
            'Additional Leave Type Cancelled.',
          );
        }
      });
  }

  protected reload(): void {
    this.service.detail(this.detail().employee.id).subscribe((detail) => {
      this.close();
      this.changed.emit(detail);
    });
  }

  protected describe(row: ExtraRow): string {
    return `${row.leaveType} ${this.period(row.startDate, row.endDate)}`;
  }

  protected period(start: string, end: string | null): string {
    return end ? `${formatIsoDate(start)} – ${formatIsoDate(end)}` : `from ${formatIsoDate(start)}`;
  }

  protected date(iso: string): string {
    return formatIsoDate(iso);
  }

  protected statusLabel(row: ExtraRow): string {
    return row.status === 'Superseded'
      ? `Superseded by ${row.supersededBy ?? 'the scheme'}`
      : row.status;
  }

  protected statusClass(row: ExtraRow): string {
    return row.status === 'Active'
      ? 'status-active'
      : row.status === 'Superseded'
        ? 'status-locked'
        : 'status-cancelled';
  }

  private save(request: Observable<EmployeeAssignmentDetail>, message: string): void {
    this.saving.set(true);
    request.subscribe({
      next: (detail) => {
        this.saving.set(false);
        this.editing.set(null);
        this.changed.emit(detail);
        this.snackBar.open(message, 'Close', { duration: 4000 });
      },
      complete: () => this.saving.set(false),
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        const unplaced = applyServerErrors(this.form, error);
        if (error.status === 400 && error.error?.errors) {
          this.bannerError.set(
            unplaced.length
              ? unplaced.join(' ')
              : 'Correct the highlighted fields, then submit again.',
          );
          return;
        }
        this.conflict.set(error.status === 409 || error.status === 404);
        this.bannerError.set(saveFailureMessage(error, 'additional Leave Type'));
      },
    });
  }

  private reset(): void {
    this.bannerError.set(null);
    this.conflict.set(false);
  }
}
