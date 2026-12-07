import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import type { ExtrasConfirmation } from '../../../shared/extras-impact';

import {
  ConditionOfService,
  LeaveScheme,
  LeaveSchemeListItem,
  LeaveSchemeValues,
  LeaveTypeOption,
  SchemeHistoryEntry,
} from './leave-schemes.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/schemes`;

@Injectable({ providedIn: 'root' })
export class LeaveSchemesService {
  private readonly http = inject(HttpClient);

  list(search?: string): Observable<LeaveSchemeListItem[]> {
    const params = search?.trim() ? new HttpParams().set('search', search.trim()) : undefined;
    return this.http.get<LeaveSchemeListItem[]>(BASE, { params });
  }

  conditionsOfService(): Observable<ConditionOfService[]> {
    return this.http.get<ConditionOfService[]>(`${BASE}/conditions-of-service`);
  }

  leaveTypeOptions(): Observable<LeaveTypeOption[]> {
    return this.http.get<LeaveTypeOption[]>(`${BASE}/leave-type-options`);
  }

  get(id: number): Observable<LeaveScheme> {
    return this.http.get<LeaveScheme>(`${BASE}/${id}`);
  }

  create(values: LeaveSchemeValues): Observable<LeaveScheme> {
    return this.http.post<LeaveScheme>(BASE, values);
  }

  /** `confirmation` confirms a previewed impact on employees' additional Leave Types (after a 428). */
  update(
    id: number,
    version: number,
    values: LeaveSchemeValues,
    confirmation: ExtrasConfirmation | null = null,
  ): Observable<LeaveScheme> {
    return this.http.put<LeaveScheme>(`${BASE}/${id}`, { ...values, version, confirmation });
  }

  end(
    id: number,
    version: number,
    endDate: string,
    confirmation: ExtrasConfirmation | null = null,
  ): Observable<LeaveScheme> {
    return this.http.post<LeaveScheme>(`${BASE}/${id}/end`, { version, endDate, confirmation });
  }

  history(id: number): Observable<SchemeHistoryEntry[]> {
    return this.http.get<SchemeHistoryEntry[]>(`${BASE}/${id}/history`);
  }
}
