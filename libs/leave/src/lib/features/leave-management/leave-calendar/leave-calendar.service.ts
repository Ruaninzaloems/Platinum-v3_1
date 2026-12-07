import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { CalendarFilters, LeaveRoster, RosterQuery } from './leave-calendar.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/calendar`;

@Injectable({ providedIn: 'root' })
export class LeaveCalendarService {
  private readonly http = inject(HttpClient);

  filters(): Observable<CalendarFilters> {
    return this.http.get<CalendarFilters>(`${BASE}/filters`);
  }

  roster(query: RosterQuery): Observable<LeaveRoster> {
    let params = new HttpParams().set('from', query.from).set('to', query.to).set('onlyWithLeave', query.onlyWithLeave);
    if (query.departmentId !== null) {
      params = params.set('departmentId', query.departmentId);
    }
    if (query.divisionId !== null) {
      params = params.set('divisionId', query.divisionId);
    }
    if (query.leaveTypeId !== null) {
      params = params.set('leaveTypeId', query.leaveTypeId);
    }
    if (query.search.trim()) {
      params = params.set('search', query.search.trim());
    }
    return this.http.get<LeaveRoster>(BASE, { params });
  }
}
