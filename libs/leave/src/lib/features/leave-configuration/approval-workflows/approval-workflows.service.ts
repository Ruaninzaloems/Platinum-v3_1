import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  ApprovalHistoryEntry,
  ApprovalMethod,
  ApprovalOverview,
  ApprovalPreview,
  ApprovalSetup,
  EmployeeOption,
  SetupPosition,
  TransactionType,
  WorkflowDetail,
  WorkflowRequest,
  WorkflowSaved,
} from './approval-workflows.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/approval-workflows`;

@Injectable({ providedIn: 'root' })
export class ApprovalWorkflowsService {
  private readonly http = inject(HttpClient);

  overview(): Observable<ApprovalOverview> {
    return this.http.get<ApprovalOverview>(BASE);
  }

  get(id: number): Observable<WorkflowDetail> {
    return this.http.get<WorkflowDetail>(`${BASE}/${id}`);
  }

  /** `version` is null for a type that has no method yet. */
  saveSetup(
    type: TransactionType,
    version: number | null,
    method: ApprovalMethod,
    organogramLevels: number | null,
  ): Observable<ApprovalSetup> {
    return this.http.put<ApprovalSetup>(`${BASE}/setup/${type}`, { version, method, organogramLevels });
  }

  create(request: WorkflowRequest): Observable<WorkflowSaved> {
    return this.http.post<WorkflowSaved>(BASE, request);
  }

  update(id: number, request: WorkflowRequest): Observable<WorkflowSaved> {
    return this.http.put<WorkflowSaved>(`${BASE}/${id}`, request);
  }

  activate(id: number, version: number): Observable<WorkflowSaved> {
    return this.http.post<WorkflowSaved>(`${BASE}/${id}/activate`, { version });
  }

  deactivate(id: number, version: number): Observable<WorkflowSaved> {
    return this.http.post<WorkflowSaved>(`${BASE}/${id}/deactivate`, { version });
  }

  history(transactionType: TransactionType | null, workflowId: number | null): Observable<ApprovalHistoryEntry[]> {
    let params = new HttpParams();
    if (transactionType) {
      params = params.set('transactionType', transactionType);
    }
    if (workflowId !== null) {
      params = params.set('workflowId', workflowId);
    }
    return this.http.get<ApprovalHistoryEntry[]>(`${BASE}/history`, { params });
  }

  searchEmployees(search: string): Observable<EmployeeOption[]> {
    return this.http.get<EmployeeOption[]>(`${BASE}/employees`, { params: new HttpParams().set('search', search) });
  }

  preview(transactionType: TransactionType, employeeId: number): Observable<ApprovalPreview> {
    return this.http.get<ApprovalPreview>(`${BASE}/preview`, {
      params: new HttpParams().set('transactionType', transactionType).set('employeeId', employeeId),
    });
  }

  /** Enabled positions that are not obsolete. */
  positions(): Observable<SetupPosition[]> {
    return this.http.get<SetupPosition[]>(`${environment.apiPrefix}/leave/setup/positions`);
  }
}
