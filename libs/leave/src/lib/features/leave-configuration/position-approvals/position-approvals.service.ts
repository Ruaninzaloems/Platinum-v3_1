import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import {
  ActingAppointment,
  ActingEmployeeOption,
  PositionApprovalDetail,
  PositionApprovalOverview,
  PositionExceptions,
  ReportingLine,
} from './position-approvals.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/position-approvals`;

export interface ChangeResult {
  changeSetId: string | null;
}

@Injectable({ providedIn: 'root' })
export class PositionApprovalsService {
  private readonly http = inject(HttpClient);

  overview(): Observable<PositionApprovalOverview> {
    return this.http.get<PositionApprovalOverview>(BASE);
  }

  exceptions(): Observable<PositionExceptions> {
    return this.http.get<PositionExceptions>(`${BASE}/exceptions`);
  }

  get(positionId: number): Observable<PositionApprovalDetail> {
    return this.http.get<PositionApprovalDetail>(`${BASE}/${positionId}`);
  }

  saveRoles(positionId: number, version: number | null, isRecommender: boolean, isApprover: boolean): Observable<ChangeResult> {
    return this.http.put<ChangeResult>(`${BASE}/${positionId}/roles`, { version, isRecommender, isApprover });
  }

  /**
   * Add Position: `subordinateId` reports to `superiorId` from `effectiveDate`. The server refuses it when the position
   * already reports to a position on or after that date; an existing line is never ended or replaced by this call.
   */
  addSubordinate(superiorId: number, subordinateId: number, effectiveDate: string): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/${subordinateId}/superior`, {
      superiorPositionId: superiorId,
      effectiveDate,
      expectedSuperiorPositionId: null,
      newLineOnly: true,
    });
  }

  endLine(line: ReportingLine, endDate: string | null): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/reporting-lines/end`, { ...lineKey(line), endDate });
  }

  deleteLine(line: ReportingLine): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/reporting-lines/delete`, lineKey(line));
  }

  addActing(positionId: number, employeeId: number, startDate: string, endDate: string | null): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/${positionId}/acting`, { employeeId, startDate, endDate });
  }

  endActing(appointment: ActingAppointment, endDate: string | null): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/acting/end`, { ...actingKey(appointment), endDate });
  }

  deleteActing(appointment: ActingAppointment): Observable<ChangeResult> {
    return this.http.post<ChangeResult>(`${BASE}/acting/delete`, actingKey(appointment));
  }

  searchEmployees(search: string): Observable<ActingEmployeeOption[]> {
    return this.http.get<ActingEmployeeOption[]>(`${BASE}/employees`, {
      params: new HttpParams().set('search', search),
    });
  }
}

function lineKey(line: ReportingLine) {
  return {
    superiorPositionId: line.superiorPositionId,
    subordinatePositionId: line.subordinatePositionId,
    startDate: line.startDate,
    expectedEndDate: line.endDate,
  };
}

function actingKey(appointment: ActingAppointment) {
  return {
    positionId: appointment.positionId,
    employeeId: appointment.employeeId,
    startDate: appointment.startDate,
    expectedEndDate: appointment.endDate,
  };
}
