import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { OPERATION_HEADER } from '../../core/operation-progress';

import {
  ApprovalAction,
  DashboardView,
  ForfeitWarning,
  InboxView,
  TeamView,
  TransactionDetail,
  TransactionListItem,
  TransactionType,
} from './workspace.models';

import { environment } from '../../environment';
/** The Leave workspace (dashboard, approvals, team, transaction detail). The API decides what each user may see. */
@Injectable({ providedIn: 'root' })
export class WorkspaceService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiPrefix}/leave/workspace`;

  dashboard(): Observable<DashboardView> {
    return this.http.get<DashboardView>(`${this.base}/dashboard`);
  }

  /** The signed-in employee's leave that will be forfeited within Leave Setup's notification days. */
  forfeitWarnings(): Observable<ForfeitWarning[]> {
    return this.http.get<ForfeitWarning[]>(`${this.base}/forfeit-warnings`);
  }

  inbox(): Observable<InboxView> {
    return this.http.get<InboxView>(`${this.base}/inbox`);
  }

  myTransactions(): Observable<TransactionListItem[]> {
    return this.http.get<TransactionListItem[]>(`${this.base}/my-transactions`);
  }

  team(): Observable<TeamView> {
    return this.http.get<TeamView>(`${this.base}/team`);
  }

  transaction(type: TransactionType, id: number): Observable<TransactionDetail> {
    return this.http.get<TransactionDetail>(`${this.base}/transactions/${type}/${id}`);
  }

  documentUrl(type: TransactionType, id: number, documentId: number): string {
    return `${this.base}/transactions/${type}/${id}/documents/${documentId}/content`;
  }

  /** Approve, decline, override or cancel (refused by the API while approval processing is switched off). */
  act(instanceId: number, action: ApprovalAction, version: number, comment: string | null, operationId?: string): Observable<unknown> {
    // Names the request so its progress can be polled: approving a large bulk upload batch takes minutes.
    const headers = operationId ? { [OPERATION_HEADER]: operationId } : undefined;
    return this.http.post(`${environment.apiPrefix}/leave/approvals/${instanceId}/${action}`, { version, comment }, { headers });
  }

  /** Cancels approved leave that has not started (its final approver or the Leave Master Approver); the balance is restored. */
  cancelApproved(type: TransactionType, id: number, reason: string): Observable<unknown> {
    return this.http.post(`${environment.apiPrefix}/leave/approvals/transactions/${type}/${id}/cancel-approved`, { reason });
  }
}
