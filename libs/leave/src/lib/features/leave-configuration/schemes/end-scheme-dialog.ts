import { DatePipe } from '@angular/common';
import { Component, inject } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { LeaveScheme } from './leave-schemes.models';

export interface EndSchemeDialogData {
  scheme: LeaveScheme;
}

/** Confirms ending a scheme and asks for its last day; closes with the ISO end date, or nothing when cancelled. */
@Component({
  selector: 'app-end-scheme-dialog',
  imports: [DatePipe, ReactiveFormsModule, MatDatepickerModule, MatDialogModule, MatIconModule],
  template: `
    <form class="end-dialog" [formGroup]="form" (ngSubmit)="confirm()" novalidate>
      <h2 class="title"><mat-icon>event_busy</mat-icon>End leave scheme</h2>
      <p class="message">
        End <strong>{{ data.scheme.description }}</strong
        >? The scheme is kept with this end date; it is not deleted. Leave types linked beyond this
        date end on it, and links that would only start later are removed.
      </p>
      <div class="form-group">
        <label for="schemeEndDate">Last day of the scheme <span class="required">*</span></label>
        <div class="date-field">
          <input
            id="schemeEndDate"
            class="form-control"
            [class.error]="error"
            formControlName="endDate"
            [matDatepicker]="endPicker"
            [min]="earliest"
            placeholder="dd/mm/yyyy"
            autocomplete="off"
          />
          <mat-datepicker-toggle [for]="endPicker" />
          <mat-datepicker #endPicker />
        </div>
        @if (error; as message) {
          <span class="form-error">{{ message }}</span>
        } @else {
          <span class="form-hint">On or after {{ earliest | date: 'dd/MM/yyyy' }}.</span>
        }
      </div>
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Cancel</button>
        <button class="btn btn-primary btn-danger" type="submit">
          <mat-icon>event_busy</mat-icon>End scheme
        </button>
      </div>
    </form>
  `,
  styles: `
    .end-dialog {
      padding: 20px 22px 18px;
      max-width: 440px;
    }
    .title {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 8px;
      font-size: 15px;
      font-weight: 700;
      color: #1e293b;
    }
    .title mat-icon {
      color: #ef5350;
    }
    .message {
      margin: 0 0 14px;
      font-size: 13px;
      line-height: 1.5;
      color: #475569;
    }
    .date-field {
      position: relative;
    }
    .date-field .form-control {
      padding-right: 40px;
    }
    .date-field mat-datepicker-toggle {
      position: absolute;
      top: 50%;
      right: 4px;
      transform: translateY(-50%);
    }
    .actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
      margin-top: 16px;
    }
    .btn-danger {
      background: #ef5350;
      border-color: #ef5350;
    }
  `,
})
export class EndSchemeDialog {
  protected readonly data = inject<EndSchemeDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<EndSchemeDialog, string>>(MatDialogRef);
  private readonly fb = inject(NonNullableFormBuilder);

  /** The scheme cannot end before today, nor before it starts. */
  protected readonly earliest = fromIsoDate(
    [this.data.scheme.today, this.data.scheme.startDate].sort().at(-1)!,
  );

  protected readonly form = this.fb.group({
    endDate: this.fb.control<Date | null>(this.earliest, Validators.required),
  });

  protected get error(): string | null {
    const control = this.form.controls.endDate;
    if (!control.touched || control.valid) {
      return null;
    }
    if (control.errors?.['matDatepickerParse']) {
      return 'Enter a valid date (dd/mm/yyyy).';
    }
    if (control.errors?.['matDatepickerMin']) {
      return 'The end date cannot be earlier than shown.';
    }
    if (control.errors?.['message']) {
      return control.errors['message'] as string;
    }
    return 'Enter the last day of the scheme.';
  }

  protected confirm(): void {
    const value = this.form.controls.endDate.value;
    const current = this.data.scheme.endDate;
    if (value && current && toIsoDate(value) >= current) {
      this.form.controls.endDate.setErrors({
        message: 'The scheme already ends on or before this date.',
      });
    }
    if (this.form.invalid || !value) {
      this.form.markAllAsTouched();
      return;
    }
    this.ref.close(toIsoDate(value));
  }
}
