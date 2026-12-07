import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  SchemeChange,
  SchemeChangeHistoryEntry,
  SchemeChangeImpact,
  SchemeChangeStart,
  SchemeChangeSummary,
  SchemeChangeValues,
} from './scheme-changes.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/scheme-changes`;

/** Leave Management › Change Scheme (/api/leave/scheme-changes). */
@Injectable({ providedIn: 'root' })
export class SchemeChangesService {
  private readonly http = inject(HttpClient);

  list(employeeId?: number): Observable<SchemeChangeSummary[]> {
    return this.http.get<SchemeChangeSummary[]>(BASE, { params: employeeId ? { employeeId } : {} });
  }

  /** The employee, the assignment a change would replace and the schemes it may move to. */
  start(employeeId: number): Observable<SchemeChangeStart> {
    return this.http.get<SchemeChangeStart>(`${BASE}/employees/${employeeId}/start`);
  }

  /** The impact of the values entered; nothing is saved. */
  preview(employeeId: number, values: SchemeChangeValues, schemeChangeId: number | null): Observable<SchemeChangeImpact> {
    return this.http.post<SchemeChangeImpact>(`${BASE}/employees/${employeeId}/preview`, { ...values, schemeChangeId });
  }

  get(id: number): Observable<SchemeChange> {
    return this.http.get<SchemeChange>(`${BASE}/${id}`);
  }

  create(employeeId: number, values: SchemeChangeValues): Observable<SchemeChange> {
    return this.http.post<SchemeChange>(BASE, { ...values, employeeId });
  }

  update(id: number, version: number, values: SchemeChangeValues): Observable<SchemeChange> {
    return this.http.put<SchemeChange>(`${BASE}/${id}`, { ...values, version });
  }

  submit(id: number, version: number): Observable<SchemeChange> {
    return this.http.post<SchemeChange>(`${BASE}/${id}/submit`, { version });
  }

  cancel(id: number, version: number, reason: string): Observable<SchemeChange> {
    return this.http.post<SchemeChange>(`${BASE}/${id}/cancel`, { version, reason });
  }

  history(id: number): Observable<SchemeChangeHistoryEntry[]> {
    return this.http.get<SchemeChangeHistoryEntry[]>(`${BASE}/${id}/history`);
  }
}
