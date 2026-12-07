import { Component, DestroyRef, effect, inject, input, output, untracked } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { Observable, map } from 'rxjs';

/*
 * How the client shows error messages (WI137634):
 *  - An action that fails or is refused (save, submit, delete, run, export...) shows its message in a pop-up, so the
 *    user sees it wherever they are on the page. Use <app-error-popup> (bound to the page's error signal) or
 *    showMessage(). That includes a check made when the button is pressed (e.g. "a reason is required to decline",
 *    "correct the highlighted fields").
 *  - A message on a field itself (its highlight and text under it) stays next to the field, and an error inside a
 *    dialog stays in that dialog (the user is working there).
 *  - A page or section that cannot be loaded, and a standing notice about the page's state, stay in place.
 */

export interface MessageDialogData {
  title: string;
  message: string;
  isError: boolean;
  /** Offers Reload next to OK (e.g. the record was changed by someone else). */
  canReload?: boolean;
}

/** What closed the pop-up: OK (or Escape / outside click) or Reload. */
export type MessageDialogResult = 'ok' | 'reload';

@Component({
  selector: 'app-message-dialog',
  imports: [MatDialogModule, MatIconModule],
  template: `
    <div class="message-dialog">
      <h2 class="message-title">
        <mat-icon [class.error]="data.isError">{{ data.isError ? 'error_outline' : 'info_outline' }}</mat-icon>
        {{ data.title }}
      </h2>
      <p class="message-text">{{ data.message }}</p>
      <div class="message-actions">
        @if (data.canReload) {
          <button class="btn" type="button" (click)="ref.close('reload')"><mat-icon>refresh</mat-icon>Reload</button>
        }
        <button class="btn btn-primary" type="button" cdkFocusInitial (click)="ref.close('ok')">OK</button>
      </div>
    </div>
  `,
  styles: `
    .message-dialog {
      padding: 20px 22px 18px;
      max-width: 460px;
    }
    .message-title {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 8px;
      font-size: 15px;
      font-weight: 700;
      color: #1e293b;
    }
    .message-title mat-icon {
      color: #3b82f6;
    }
    .message-title mat-icon.error {
      color: #ef5350;
    }
    .message-text {
      margin: 0 0 18px;
      font-size: 13px;
      line-height: 1.5;
      color: #475569;
      white-space: pre-line;
    }
    .message-actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }
  `,
})
export class MessageDialog {
  protected readonly data = inject<MessageDialogData>(MAT_DIALOG_DATA);
  protected readonly ref = inject<MatDialogRef<MessageDialog, MessageDialogResult>>(MatDialogRef);
}

/** Opens the message pop-up; emits once when it closes ('reload' only when Reload was chosen). */
export function showMessage(
  dialog: MatDialog,
  title: string,
  message: string,
  options: { isError?: boolean; canReload?: boolean } = {},
): Observable<MessageDialogResult> {
  const isError = options.isError ?? true;
  return dialog
    .open<MessageDialog, MessageDialogData, MessageDialogResult>(MessageDialog, {
      data: { title, message, isError, canReload: options.canReload },
      autoFocus: 'dialog',
      panelClass: 'platinum-dialog',
      role: isError ? 'alertdialog' : 'dialog',
    })
    .afterClosed()
    .pipe(map((result) => result ?? 'ok'));
}

/**
 * Shows a page's error message in a pop-up whenever it is set, in place of an error banner:
 *
 *   <app-error-popup [message]="saveError()" [canReload]="conflict()" (reload)="load()" (dismissed)="saveError.set(null)" />
 *
 * Bind (dismissed) to clear the message, so the same message shows again if the action fails again.
 */
@Component({
  selector: 'app-error-popup',
  template: '',
})
export class ErrorPopup {
  private readonly dialog = inject(MatDialog);

  readonly message = input<string | null | undefined>(null);
  readonly title = input('Not saved');
  readonly canReload = input(false);
  readonly dismissed = output<void>();
  readonly reload = output<void>();

  constructor() {
    // The pop-up stays open if the user leaves the page, but then nothing is reported back to the destroyed page.
    let destroyed = false;
    inject(DestroyRef).onDestroy(() => (destroyed = true));
    effect(() => {
      const message = this.message();
      if (!message) {
        return;
      }
      untracked(() =>
        showMessage(this.dialog, this.title(), message, { canReload: this.canReload() }).subscribe((result) => {
          if (destroyed) {
            return;
          }
          this.dismissed.emit();
          if (result === 'reload') {
            this.reload.emit();
          }
        }),
      );
    });
  }
}
