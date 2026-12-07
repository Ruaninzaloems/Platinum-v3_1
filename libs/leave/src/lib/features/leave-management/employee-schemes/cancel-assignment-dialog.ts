import { Component, inject } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';

export interface CancelAssignmentDialogData {
  /** e.g. "Municipal Staff from 01/10/2026". */
  label: string;
  /** What is being cancelled; defaults to "assignment". */
  noun?: string;
  /** Longest reason allowed; defaults to 500. Leave requests and adjustments allow 100 (V3). */
  maxLength?: number;
  /** Message when the reason is blank; defaults to "A reason for cancelling is required.". */
  requiredMessage?: string;
}

/** Confirms cancelling an assignment and asks for the mandatory reason; closes with the reason, or nothing. */
@Component({
  selector: 'app-cancel-assignment-dialog',
  imports: [ReactiveFormsModule, MatDialogModule, MatIconModule],
  template: `
    <form class="cancel-dialog" [formGroup]="form" (ngSubmit)="confirm()" novalidate>
      <h2 class="title"><mat-icon>block</mat-icon>Cancel {{ noun }}</h2>
      <p class="message">
        Cancel <strong>{{ data.label }}</strong
        >? It is kept with its history and marked Cancelled; it is not deleted and no longer counts
        as the employee's {{ noun }}.
      </p>
      <div class="form-group">
        <label for="cancelReason">Reason for cancelling <span class="required">*</span></label>
        <textarea
          id="cancelReason"
          class="form-control"
          [class.error]="error"
          formControlName="reason"
          [attr.maxlength]="maxLength"
          rows="3"
        ></textarea>
        @if (error) {
          <span class="form-error">{{ error }}</span>
        }
      </div>
      <div class="actions">
        <button class="btn" type="button" (click)="ref.close()">Keep {{ noun }}</button>
        <button class="btn btn-primary btn-danger" type="submit">
          <mat-icon>block</mat-icon>Cancel {{ noun }}
        </button>
      </div>
    </form>
  `,
  styles: `
    .cancel-dialog {
      padding: 20px 22px 18px;
      max-width: 460px;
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
export class CancelAssignmentDialog {
  protected readonly data = inject<CancelAssignmentDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<CancelAssignmentDialog, string>>(MatDialogRef);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly noun = this.data.noun ?? 'assignment';
  protected readonly maxLength = this.data.maxLength ?? 500;

  protected readonly form = this.fb.group({ reason: ['', Validators.required] });
  protected error: string | null = null;

  protected confirm(): void {
    const reason = this.form.controls.reason.value.trim();
    if (!reason) {
      this.error = this.data.requiredMessage ?? 'A reason for cancelling is required.';
      return;
    }
    this.ref.close(reason);
  }
}
