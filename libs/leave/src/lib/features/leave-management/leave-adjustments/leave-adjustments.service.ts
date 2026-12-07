import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { CaptureEmployeeOption, LeaveDocument } from '../leave-requests/leave-requests.models';
import {
  AdjustmentContext,
  AdjustmentPreview,
  LeaveAdjustment,
  LeaveAdjustmentHistoryItem,
  LeaveAdjustmentSummary,
  LeaveAdjustmentValues,
} from './leave-adjustments.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/adjustments`;

/** Leave Management › Leave Adjustments: Opening Balances, Adjustments (+/-) and Encashments. */
@Injectable({ providedIn: 'root' })
export class LeaveAdjustmentsService {
  private readonly http = inject(HttpClient);

  searchEmployees(search: string): Observable<CaptureEmployeeOption[]> {
    return this.http.get<CaptureEmployeeOption[]>(`${BASE}/employees`, { params: { search } });
  }

  context(employeeId: number): Observable<AdjustmentContext> {
    return this.http.get<AdjustmentContext>(`${BASE}/employees/${employeeId}/context`);
  }

  preview(employeeId: number, values: LeaveAdjustmentValues, adjustmentId: number | null): Observable<AdjustmentPreview> {
    return this.http.post<AdjustmentPreview>(`${BASE}/employees/${employeeId}/preview`, { ...values, adjustmentId });
  }

  list(): Observable<LeaveAdjustmentSummary[]> {
    return this.http.get<LeaveAdjustmentSummary[]>(BASE);
  }

  get(id: number): Observable<LeaveAdjustment> {
    return this.http.get<LeaveAdjustment>(`${BASE}/${id}`);
  }

  create(employeeId: number, values: LeaveAdjustmentValues): Observable<LeaveAdjustment> {
    return this.http.post<LeaveAdjustment>(BASE, { ...values, employeeId });
  }

  update(id: number, version: number, values: LeaveAdjustmentValues): Observable<LeaveAdjustment> {
    return this.http.put<LeaveAdjustment>(`${BASE}/${id}`, { ...values, version });
  }

  /** Submits a draft for approval (an Opening Balance also needs Capture Opening Balances). */
  submit(id: number, version: number): Observable<LeaveAdjustment> {
    return this.http.post<LeaveAdjustment>(`${BASE}/${id}/submit`, { version });
  }

  cancel(id: number, version: number, reason: string): Observable<LeaveAdjustment> {
    return this.http.post<LeaveAdjustment>(`${BASE}/${id}/cancel`, { version, reason });
  }

  history(id: number): Observable<LeaveAdjustmentHistoryItem[]> {
    return this.http.get<LeaveAdjustmentHistoryItem[]>(`${BASE}/${id}/history`);
  }

  documents(id: number): Observable<LeaveDocument[]> {
    return this.http.get<LeaveDocument[]>(`${BASE}/${id}/documents`);
  }

  upload(id: number, file: File, description: string, replacesDocumentId: number | null): Observable<LeaveDocument> {
    const form = new FormData();
    form.append('file', file, file.name);
    if (description.trim()) {
      form.append('description', description.trim());
    }
    if (replacesDocumentId !== null) {
      form.append('replacesDocumentId', String(replacesDocumentId));
    }
    return this.http.post<LeaveDocument>(`${BASE}/${id}/documents`, form);
  }

  deleteDocument(id: number, documentId: number): Observable<void> {
    return this.http.delete<void>(`${BASE}/${id}/documents/${documentId}`);
  }

  documentUrl(id: number, documentId: number): string {
    return `${BASE}/${id}/documents/${documentId}/content`;
  }
}
