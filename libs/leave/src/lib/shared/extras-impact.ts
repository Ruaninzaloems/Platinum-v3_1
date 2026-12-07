import { HttpErrorResponse } from '@angular/common/http';
import { MatDialog } from '@angular/material/dialog';
import { EMPTY, Observable, catchError, switchMap, throwError } from 'rxjs';

import { ExtrasImpactDialog, ExtrasImpactDialogData } from './extras-impact-dialog';

/**
 * Writes that change employees' additional Leave Types (U3) answer 428 Precondition Required with an impact
 * preview. The user reviews it, chooses Reinstate/Cancel for segments that lose scheme coverage, and the write is
 * repeated with the confirmation; the server re-plans inside its locked transaction and accepts it only while the
 * token still matches.
 */
export type ExtraImpactKind =
  'StaysActive' | 'Superseded' | 'CoverageLost' | 'Reinstated' | 'Cancelled';

export type ExtraResolution = 'Reinstate' | 'Cancel';

export interface ExtraImpactItem {
  employeeId: number;
  employeeName: string;
  /** The existing row; null for a row the change creates. Resolutions are keyed by it. */
  extraId: number | null;
  leaveTypeId: number;
  leaveType: string;
  startDate: string;
  endDate: string;
  kind: ExtraImpactKind;
  providedBy: string | null;
}

export interface ExtrasImpact {
  token: string;
  requiresResolution: boolean;
  items: ExtraImpactItem[];
}

export interface ExtrasConfirmation {
  token: string;
  resolutions: { extraId: number; action: ExtraResolution }[];
  changeReason: string | null;
}

/**
 * Sends a write; when it answers 428 with an impact, shows the impact dialog and repeats the write with the user's
 * confirmation (again if the impact changed in the meantime). Completes without a value when the user backs out.
 */
export function withImpactConfirmation<T>(
  dialog: MatDialog,
  send: (confirmation: ExtrasConfirmation | null) => Observable<T>,
  confirmation: ExtrasConfirmation | null = null,
): Observable<T> {
  return send(confirmation).pipe(
    catchError((error: unknown) => {
      const impact =
        error instanceof HttpErrorResponse && error.status === 428 ? error.error?.impact : null;
      if (!impact) {
        return throwError(() => error);
      }
      return dialog
        .open<ExtrasImpactDialog, ExtrasImpactDialogData, ExtrasConfirmation>(ExtrasImpactDialog, {
          data: { impact, message: (error as HttpErrorResponse).error?.title ?? null },
          autoFocus: 'first-tabbable',
          panelClass: 'platinum-dialog',
          maxWidth: '760px',
        })
        .afterClosed()
        .pipe(
          switchMap((result) => (result ? withImpactConfirmation(dialog, send, result) : EMPTY)),
        );
    }),
  );
}
