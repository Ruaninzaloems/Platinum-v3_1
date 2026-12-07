import { Component, inject } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

import { MAX_YEAR } from './public-holidays.models';

export interface EndHolidayDialogData {
  description: string;
  yearFrom: number;
  /** Suggested last year (the current year). */
  suggested: number;
}

/** Asks for the last year a recurring holiday applies; closes with that year (the new Year To), or nothing. */
@Component({
  selector: 'app-end-holiday-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatIconModule],
  template: `
    <form class="end-dialog" [formGroup]="form" (ngSubmit)="confirm()" novalidate>
      <h2 class="title"><mat-icon>event_busy</mat-icon>End recurring holiday</h2>
      <p class="message">
        <strong>{{ data.description }}</strong> stops applying after the year you enter. The record
        is kept and its earlier years are unchanged. To use a different date from the next year, add
        a new holiday.
      </p>
      <div class="form-group">
        <label for="lastYear">Last year it applies <span class="required">*</span></label>
        <input
          id="lastYear"
          class="form-control"
          [class.error]="error"
          type="number"
          formControlName="lastYear"
          [min]="data.yearFrom"
          [max]="maxLastYear"
        />
        @if (error; as message) {
          <span class="form-error">{{ message }}</span>
        } @else {
          <span class="form-hint">From {{ data.yearFrom }} to {{ maxLastYear }}.</span>
        }
      </div>
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Cancel</button>
        <button class="btn btn-primary btn-danger" type="submit">
          <mat-icon>event_busy</mat-icon>End after this year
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
export class EndHolidayDialog {
  protected readonly data = inject<EndHolidayDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<EndHolidayDialog, number>>(MatDialogRef);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly maxLastYear = MAX_YEAR - 1;
  protected readonly form = this.fb.group({
    lastYear: this.fb.control<number | null>(
      Math.max(this.data.suggested, this.data.yearFrom),
      Validators.required,
    ),
  });
  protected error: string | null = null;

  protected confirm(): void {
    const year = this.form.controls.lastYear.value;
    if (year === null || !Number.isInteger(year)) {
      this.error = 'Enter the last year as a whole number.';
      return;
    }
    if (year < this.data.yearFrom || year > this.maxLastYear) {
      this.error = `The last year must be from ${this.data.yearFrom} to ${this.maxLastYear}.`;
      return;
    }
    this.ref.close(year);
  }
}
