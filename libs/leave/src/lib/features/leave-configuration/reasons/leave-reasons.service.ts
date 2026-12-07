import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  LeaveReason,
  LeaveReasonHistoryEntry,
  LeaveReasonListItem,
  LeaveReasonTypeOption,
  LeaveReasonValues,
} from './leave-reasons.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/reasons`;

@Injectable({ providedIn: 'root' })
export class LeaveReasonsService {
  private readonly http = inject(HttpClient);

  list(): Observable<LeaveReasonListItem[]> {
    return this.http.get<LeaveReasonListItem[]>(BASE);
  }

  leaveTypes(): Observable<LeaveReasonTypeOption[]> {
    return this.http.get<LeaveReasonTypeOption[]>(`${BASE}/leave-types`);
  }

  get(id: number): Observable<LeaveReason> {
    return this.http.get<LeaveReason>(`${BASE}/${id}`);
  }

  create(values: LeaveReasonValues): Observable<LeaveReason> {
    return this.http.post<LeaveReason>(BASE, values);
  }

  update(id: number, version: number, values: LeaveReasonValues): Observable<LeaveReason> {
    return this.http.put<LeaveReason>(`${BASE}/${id}`, { ...values, version });
  }

  history(id: number): Observable<LeaveReasonHistoryEntry[]> {
    return this.http.get<LeaveReasonHistoryEntry[]>(`${BASE}/${id}/history`);
  }
}
