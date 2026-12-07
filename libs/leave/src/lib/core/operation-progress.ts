import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of, switchMap, timer } from 'rxjs';

import { environment } from '../environment';
/** The request header that names a long-running request, so its progress can be polled. */
export const OPERATION_HEADER = 'X-Operation-Id';

/** GET /api/leave/operations/{id}: how far a long-running request has got. */
export interface OperationProgress {
  phase: string;
  /** Items done in the current phase. */
  done: number;
  /** Items in the current phase; null when the phase has no count. */
  total: number | null;
  startedAt: string;
  phaseStartedAt: string;
  updatedAt: string;
}

/**
 * Long-running requests (loading thousands of opening balances, approving a large batch) report their progress on
 * the server. The page names the request with {@link newId} and {@link headers}, then {@link poll}s while it waits.
 */
@Injectable({ providedIn: 'root' })
export class OperationProgressService {
  private readonly http = inject(HttpClient);

  newId(): string {
    return typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? crypto.randomUUID()
      : 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
          const r = (Math.random() * 16) | 0;
          return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
        });
  }

  headers(operationId: string | undefined): HttpHeaders | undefined {
    return operationId ? new HttpHeaders({ [OPERATION_HEADER]: operationId }) : undefined;
  }

  /** The progress every second from {@link firstAfterMs}; null until the request has reported anything (or when the poll fails). */
  poll(operationId: string, everyMs = 1000, firstAfterMs = 1000): Observable<OperationProgress | null> {
    return timer(firstAfterMs, everyMs).pipe(
      switchMap(() =>
        this.http
          .get<OperationProgress>(`${environment.apiPrefix}/leave/operations/${operationId}`, { observe: 'response' })
          .pipe(
            map((response) => (response.status === 204 ? null : response.body)),
            catchError(() => of(null)),
          ),
      ),
    );
  }
}
