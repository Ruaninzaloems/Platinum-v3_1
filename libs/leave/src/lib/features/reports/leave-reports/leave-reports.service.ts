import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { LeaveRegisterFilters } from '../leave-register/leave-register.models';
import { LeaveReport, LeaveReportKey, LeaveReportQuery } from './leave-reports.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/reports`;

@Injectable({ providedIn: 'root' })
export class LeaveReportsService {
  private readonly http = inject(HttpClient);

  filters(): Observable<LeaveRegisterFilters> {
    return this.http.get<LeaveRegisterFilters>(`${BASE}/filters`);
  }

  run(report: LeaveReportKey, query: LeaveReportQuery): Observable<LeaveReport> {
    return this.http.get<LeaveReport>(`${BASE}/${report}`, { params: params(query) });
  }

  export(report: LeaveReportKey, query: LeaveReportQuery): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/${report}/export`, { params: params(query), observe: 'response', responseType: 'blob' });
  }
}

function params(query: LeaveReportQuery): HttpParams {
  let result = new HttpParams().set('to', query.to);
  if (query.from) {
    result = result.set('from', query.from);
  }
  if (query.search.trim()) {
    result = result.set('search', query.search.trim());
  }
  if (query.status) {
    result = result.set('status', query.status);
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
