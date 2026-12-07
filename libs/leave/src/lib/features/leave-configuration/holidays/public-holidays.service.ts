import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { ExportFormat } from '../types/leave-types.models';
import {
  ExportView,
  PublicHoliday,
  PublicHolidayHistoryEntry,
  PublicHolidayList,
  PublicHolidayValues,
} from './public-holidays.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/public-holidays`;

@Injectable({ providedIn: 'root' })
export class PublicHolidaysService {
  private readonly http = inject(HttpClient);

  list(year: number): Observable<PublicHolidayList> {
    return this.http.get<PublicHolidayList>(BASE, { params: new HttpParams().set('year', year) });
  }

  get(id: number): Observable<PublicHoliday> {
    return this.http.get<PublicHoliday>(`${BASE}/${id}`);
  }

  create(values: PublicHolidayValues): Observable<PublicHoliday> {
    return this.http.post<PublicHoliday>(BASE, values);
  }

  update(id: number, version: number, values: PublicHolidayValues): Observable<PublicHoliday> {
    return this.http.put<PublicHoliday>(`${BASE}/${id}`, { ...values, version });
  }

  history(id: number): Observable<PublicHolidayHistoryEntry[]> {
    return this.http.get<PublicHolidayHistoryEntry[]>(`${BASE}/${id}/history`);
  }

  export(year: number, view: ExportView, format: ExportFormat): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/export`, {
      params: new HttpParams().set('year', year).set('view', view).set('format', format),
      observe: 'response',
      responseType: 'blob',
    });
  }
}
