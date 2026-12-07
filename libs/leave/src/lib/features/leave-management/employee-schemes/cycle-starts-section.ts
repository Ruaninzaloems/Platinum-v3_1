import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Observable } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, saveFailureMessage } from '../../../core/forms';
import { ErrorPopup } from '../../../shared/error-popup';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from './cancel-assignment-dialog';
import {
  CycleStartOption,
  CycleStartRow,
  CycleStartValues,
  EmployeeCycleStarts,
  formatIsoDate,
} from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

const LABELS: Record<string, string> = {
  leaveTypeId: 'Leave Type',
  startDate: 'Cycle Start Date',
  reason: 'Reason',
  changeReason: 'Reason for the change',
};

/**
 * Cycle start dates of one employee (docs/employment-change-design.md §6): a Leave Type whose cycles start on the
 * employee's start date restarts them on the date given, for example when the employee was linked to it years after
 * joining. Locked once accruals or cycle ends are posted under it.
 */
@Component({
  selector: 'app-cycle-starts-section',
  imports: [DatePipe, ErrorPopup, ReactiveFormsModule, MatDatepickerModule, MatIconModule],
  templateUrl: './cycle-starts-section.html',
  styleUrls: ['./extra-leave-types-section.scss', './cycle-starts-section.scss'],
})
export class CycleStartsSection {
  readonly employeeId = input.required<number>();
  /** True while another editor on the page is open or saving. */
  readonly locked = input(false);

  private readonly service = inject(EmployeeSchemesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly data = signal<EmployeeCycleStarts | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly editing = signal<{ row: CycleStartRow | null } | null>(null);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly showHistory = signal(false);

  protected readonly form = this.fb.group({
    leaveTypeId: this.fb.control<number | null>(null, Validators.required),
    startDate: this.fb.control<Date | null>(null, Validators.required),
    reason: ['', [Validators.required, Validators.maxLength(500)]],
    changeReason: ['', Validators.maxLength(500)],
  });

  protected readonly canChange = computed(() => !this.locked() && !this.editing() && !this.saving());

  /** The selected Leave Type, for the "posted up to" hint and the restart warning. */
  protected readonly selected = signal<CycleStartOption | null>(null);

  constructor() {
    effect(() => {
      const id = this.employeeId();
      untracked(() => this.load(id));
    });
    this.form.controls.leaveTypeId.valueChanges.subscribe((id) =>
      this.selected.set(this.data()?.options.find((o) => o.leaveTypeId === id) ?? null),
    );
  }

  protected startCreate(): void {
    this.reset();
    this.form.reset({ leaveTypeId: null, startDate: null, reason: '', changeReason: '' });
    this.form.controls.leaveTypeId.enable();
    this.editing.set({ row: null });
  }

  protected startCorrect(row: CycleStartRow): void {
    this.reset();
    this.form.reset({
      leaveTypeId: row.leaveTypeId,
      startDate: fromIsoDate(row.startDate),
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
    if (!value.reason.trim()) {
      this.form.controls.reason.setErrors({ required: true });
    }
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const values: CycleStartValues = {
      leaveTypeId: value.leaveTypeId,
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      reason: value.reason.trim(),
    };
    const employeeId = this.employeeId();
    const row = editing.row;
    this.save(
      row
        ? this.service.correctCycleStart(employeeId, row.id, {
            ...values,
            version: row.version,
            changeReason: value.changeReason.trim(),
          })
        : this.service.createCycleStart(employeeId, values),
      row ? 'Cycle Start Date Changed Successfully.' : 'Cycle Start Date Saved Successfully.',
    );
  }

  protected cancelRow(row: CycleStartRow): void {
    this.dialog
      .open<CancelAssignmentDialog, CancelAssignmentDialogData, string>(CancelAssignmentDialog, {
        data: { label: this.describe(row), noun: 'cycle start date' },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((reason) => {
        if (reason) {
          this.save(
            this.service.cancelCycleStart(this.employeeId(), row.id, row.version, reason),
            'Cycle Start Date Cancelled.',
          );
        }
      });
  }

  protected reload(): void {
    this.close();
    this.load(this.employeeId());
  }

  protected describe(row: CycleStartRow): string {
    return `${row.leaveType} from ${formatIsoDate(row.startDate)}`;
  }

  protected date(iso: string | null): string {
    return iso ? formatIsoDate(iso) : '';
  }

  protected cycleLength(months: number): string {
    return months % 12 === 0 ? `${months / 12}-year` : `${months}-month`;
  }

  private load(employeeId: number): void {
    this.loadError.set(null);
    this.service.cycleStarts(employeeId).subscribe({
      next: (data) => this.data.set(data),
      error: (error: HttpErrorResponse) =>
        this.loadError.set(saveFailureMessage(error, 'cycle start dates')),
    });
  }

  private save(request: Observable<EmployeeCycleStarts>, message: string): void {
    this.saving.set(true);
    request.subscribe({
      next: (data) => {
        this.saving.set(false);
        this.editing.set(null);
        this.data.set(data);
        this.snackBar.open(message, 'Close', { duration: 4000 });
      },
      complete: () => this.saving.set(false),
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        const unplaced = applyServerErrors(this.form, error);
        if (error.status === 400 && error.error?.errors) {
          this.bannerError.set(
            unplaced.length ? unplaced.join(' ') : 'Correct the highlighted fields, then submit again.',
          );
          return;
        }
        this.conflict.set(error.status === 409 || error.status === 404);
        this.bannerError.set(saveFailureMessage(error, 'cycle start date'));
      },
    });
  }

  private reset(): void {
    this.bannerError.set(null);
    this.conflict.set(false);
  }
}
