import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { LeaveRegisterFilters, LeaveRegisterQuery, LeaveRegisterReport } from './leave-register.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/reports/leave-register`;

@Injectable({ providedIn: 'root' })
export class LeaveRegisterService {
  private readonly http = inject(HttpClient);

  filters(): Observable<LeaveRegisterFilters> {
    return this.http.get<LeaveRegisterFilters>(`${BASE}/filters`);
  }

  run(query: LeaveRegisterQuery): Observable<LeaveRegisterReport> {
    return this.http.get<LeaveRegisterReport>(BASE, { params: params(query) });
  }

  export(query: LeaveRegisterQuery): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/export`, { params: params(query), observe: 'response', responseType: 'blob' });
  }
}

function params(query: LeaveRegisterQuery): HttpParams {
  let result = new HttpParams().set('from', query.from).set('to', query.to);
  if (query.search.trim()) {
    result = result.set('search', query.search.trim());
  }
  const optional: [string, number | null][] = [
    ['departmentId', query.departmentId],
    ['divisionId', query.divisionId],
    ['cycleId', query.cycleId],
    ['leaveSchemeId', query.leaveSchemeId],
    ['leaveTypeId', query.leaveTypeId],
  ];
  for (const [name, value] of optional) {
    if (value !== null) {
      result = result.set(name, value);
    }
  }
  return result;
}
