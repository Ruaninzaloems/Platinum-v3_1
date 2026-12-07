import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  ExportFormat,
  HistoryEntry,
  LeaveType,
  LeaveTypeListItem,
  LeaveTypeLookups,
  LeaveTypeRuleValues,
  LeaveTypeValues,
} from './leave-types.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/types`;

@Injectable({ providedIn: 'root' })
export class LeaveTypesService {
  private readonly http = inject(HttpClient);

  list(search?: string): Observable<LeaveTypeListItem[]> {
    const params = search?.trim() ? new HttpParams().set('search', search.trim()) : undefined;
    return this.http.get<LeaveTypeListItem[]>(BASE, { params });
  }

  lookups(): Observable<LeaveTypeLookups> {
    return this.http.get<LeaveTypeLookups>(`${BASE}/lookups`);
  }

  get(id: number): Observable<LeaveType> {
    return this.http.get<LeaveType>(`${BASE}/${id}`);
  }

  create(values: LeaveTypeValues): Observable<LeaveType> {
    return this.http.post<LeaveType>(BASE, values);
  }

  update(id: number, version: number, values: LeaveTypeValues): Observable<LeaveType> {
    return this.http.put<LeaveType>(`${BASE}/${id}`, { ...values, version });
  }

  addRule(id: number, values: LeaveTypeRuleValues): Observable<LeaveType> {
    return this.http.post<LeaveType>(`${BASE}/${id}/rules`, values);
  }

  updateRule(
    id: number,
    ruleId: number,
    version: number,
    values: LeaveTypeRuleValues,
  ): Observable<LeaveType> {
    return this.http.put<LeaveType>(`${BASE}/${id}/rules/${ruleId}`, { ...values, version });
  }

  deleteRule(id: number, ruleId: number, version: number): Observable<LeaveType> {
    return this.http.delete<LeaveType>(`${BASE}/${id}/rules/${ruleId}`, {
      params: new HttpParams().set('version', version),
    });
  }

  history(id: number): Observable<HistoryEntry[]> {
    return this.http.get<HistoryEntry[]>(`${BASE}/${id}/history`);
  }

  ruleHistory(id: number): Observable<HistoryEntry[]> {
    return this.http.get<HistoryEntry[]>(`${BASE}/${id}/rules/history`);
  }

  exportRules(id: number, format: ExportFormat): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/${id}/rules/export`, {
      params: new HttpParams().set('format', format),
      observe: 'response',
      responseType: 'blob',
    });
  }
}
