import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  CaptureContext,
  CaptureEmployeeOption,
  CaptureMode,
  CapturePreview,
  LeaveDocument,
  LeaveRequest,
  LeaveRequestHistoryItem,
  LeaveRequestStatus,
  LeaveRequestSummary,
  LeaveRequestValues,
} from './leave-requests.models';
import { EmployeeCalendar } from '../my-calendar/my-calendar.models';

import { environment } from '../../../environment';
const HR = `${environment.apiPrefix}/leave/capture`;
const SELF = `${environment.apiPrefix}/leave/self-service`;

/**
 * Both capture pages. HR calls name the employee; Self-Service calls never do (the API uses the signed-in user's own
 * employee). Everything about one request goes to `{base}/requests/{id}` on either side.
 */
@Injectable({ providedIn: 'root' })
export class LeaveRequestsService {
  private readonly http = inject(HttpClient);

  base(mode: CaptureMode): string {
    return mode === 'hr' ? HR : SELF;
  }

  searchEmployees(search: string): Observable<CaptureEmployeeOption[]> {
    return this.http.get<CaptureEmployeeOption[]>(`${HR}/employees`, { params: { search } });
  }

  context(mode: CaptureMode, employeeId: number | null): Observable<CaptureContext> {
    return mode === 'hr'
      ? this.http.get<CaptureContext>(`${HR}/employees/${employeeId}/context`)
      : this.http.get<CaptureContext>(`${SELF}/context`);
  }

  preview(mode: CaptureMode, employeeId: number | null, values: LeaveRequestValues, requestId: number | null): Observable<CapturePreview> {
    const body = { ...values, requestId };
    return mode === 'hr'
      ? this.http.post<CapturePreview>(`${HR}/employees/${employeeId}/preview`, body)
      : this.http.post<CapturePreview>(`${SELF}/preview`, body);
  }

  list(mode: CaptureMode, filter: { employeeId?: number | null; status?: LeaveRequestStatus | null } = {}): Observable<LeaveRequestSummary[]> {
    let params = new HttpParams();
    if (mode === 'hr' && filter.employeeId) {
      params = params.set('employeeId', filter.employeeId);
    }
    if (mode === 'hr' && filter.status) {
      params = params.set('status', filter.status);
    }
    return this.http.get<LeaveRequestSummary[]>(`${this.base(mode)}/requests`, { params });
  }

  get(mode: CaptureMode, id: number): Observable<LeaveRequest> {
    return this.http.get<LeaveRequest>(`${this.base(mode)}/requests/${id}`);
  }

  create(mode: CaptureMode, employeeId: number | null, values: LeaveRequestValues): Observable<LeaveRequest> {
    const body = mode === 'hr' ? { ...values, employeeId } : values;
    return this.http.post<LeaveRequest>(`${this.base(mode)}/requests`, body);
  }

  update(mode: CaptureMode, id: number, version: number, values: LeaveRequestValues): Observable<LeaveRequest> {
    return this.http.put<LeaveRequest>(`${this.base(mode)}/requests/${id}`, { ...values, version });
  }

  /** Submits a draft for approval: it is revalidated and its days are reserved (pending). */
  submit(mode: CaptureMode, id: number, version: number): Observable<LeaveRequest> {
    return this.http.post<LeaveRequest>(`${this.base(mode)}/requests/${id}/submit`, { version });
  }

  /** Cancels a draft, a pending request, or approved leave (final approver or Leave Master Approver only). */
  cancel(mode: CaptureMode, id: number, version: number, reason: string): Observable<LeaveRequest> {
    return this.http.post<LeaveRequest>(`${this.base(mode)}/requests/${id}/cancel`, { version, reason });
  }

  history(mode: CaptureMode, id: number): Observable<LeaveRequestHistoryItem[]> {
    return this.http.get<LeaveRequestHistoryItem[]>(`${this.base(mode)}/requests/${id}/history`);
  }

  documents(mode: CaptureMode, id: number): Observable<LeaveDocument[]> {
    return this.http.get<LeaveDocument[]>(`${this.base(mode)}/requests/${id}/documents`);
  }

  upload(mode: CaptureMode, id: number, file: File, description: string, replacesDocumentId: number | null): Observable<LeaveDocument> {
    const form = new FormData();
    form.append('file', file, file.name);
    if (description.trim()) {
      form.append('description', description.trim());
    }
    if (replacesDocumentId !== null) {
      form.append('replacesDocumentId', String(replacesDocumentId));
    }
    return this.http.post<LeaveDocument>(`${this.base(mode)}/requests/${id}/documents`, form);
  }

  deleteDocument(mode: CaptureMode, id: number, documentId: number): Observable<void> {
    return this.http.delete<void>(`${this.base(mode)}/requests/${id}/documents/${documentId}`);
  }

  /** My Calendar: the signed-in employee's shifts, public holidays and leave (every active status). */
  myCalendar(from: string, to: string): Observable<EmployeeCalendar> {
    return this.http.get<EmployeeCalendar>(`${SELF}/calendar`, { params: { from, to } });
  }

  documentUrl(mode: CaptureMode, id: number, documentId: number): string {
    return `${this.base(mode)}/requests/${id}/documents/${documentId}/content`;
  }
}
