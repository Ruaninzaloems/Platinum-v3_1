import { Component, inject } from '@angular/core';
import {
  MAT_DIALOG_DATA,
  MatDialog,
  MatDialogModule,
  MatDialogRef,
} from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { Observable, map } from 'rxjs';

export interface ConfirmDialogData {
  title: string;
  message: string;
  confirmLabel: string;
  danger?: boolean;
}

/** Material confirmation dialog in the V2 card style; closes with true when confirmed. */
@Component({
  selector: 'app-confirm-dialog',
  imports: [MatDialogModule, MatIconModule],
  template: `
    <div class="confirm">
      <h2 class="confirm-title">
        <mat-icon [class.danger]="data.danger">{{
          data.danger ? 'warning' : 'help_outline'
        }}</mat-icon>
        {{ data.title }}
      </h2>
      <p class="confirm-message">{{ data.message }}</p>
      <div class="confirm-actions">
        <button class="btn" type="button" (click)="close(false)">Cancel</button>
        <button
          class="btn btn-primary"
          [class.btn-danger]="data.danger"
          type="button"
          cdkFocusInitial
          (click)="close(true)"
        >
          {{ data.confirmLabel }}
        </button>
      </div>
    </div>
  `,
  styles: `
    .confirm {
      padding: 20px 22px 18px;
      max-width: 420px;
    }
    .confirm-title {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 8px;
      font-size: 15px;
      font-weight: 700;
      color: #1e293b;
    }
    .confirm-title mat-icon {
      color: #3b82f6;
    }
    .confirm-title mat-icon.danger {
      color: #ef5350;
    }
    .confirm-message {
      margin: 0 0 18px;
      font-size: 13px;
      line-height: 1.5;
      color: #475569;
    }
    .confirm-actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }
    .btn-danger {
      background: #ef5350;
      border-color: #ef5350;
    }
  `,
})
export class ConfirmDialog {
  protected readonly data = inject<ConfirmDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<ConfirmDialog, boolean>>(MatDialogRef);

  protected close(confirmed: boolean): void {
    this.ref.close(confirmed);
  }
}

/** Opens the confirmation dialog; emits true only when the user confirms. */
export function confirmAction(dialog: MatDialog, data: ConfirmDialogData): Observable<boolean> {
  return dialog
    .open<ConfirmDialog, ConfirmDialogData, boolean>(ConfirmDialog, {
      data,
      autoFocus: 'dialog',
      panelClass: 'platinum-dialog',
    })
    .afterClosed()
    .pipe(map((confirmed) => confirmed === true));
}
