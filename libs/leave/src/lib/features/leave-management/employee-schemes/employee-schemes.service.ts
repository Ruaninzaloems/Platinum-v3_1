import { HttpClient, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { OPERATION_HEADER } from '../../../core/operation-progress';

import {
  AssignmentHistoryEntry,
  AssignmentValues,
  CycleStartValues,
  EmployeeAssignmentDetail,
  EmployeeCycleStarts,
  EmployeeBalances,
  ExtraHistoryEntry,
  ExtraValues,
  ImportPreview,
  ImportResult,
  EmployeeLeaveCheck,
  EmployeeLeaveOverview,
  LegacyAssignmentPreview,
  LegacyAssignmentResult,
} from './employee-schemes.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/employee-schemes`;

@Injectable({ providedIn: 'root' })
export class EmployeeSchemesService {
  private readonly http = inject(HttpClient);

  overview(): Observable<EmployeeLeaveOverview> {
    return this.http.get<EmployeeLeaveOverview>(BASE);
  }

  /** "Check employee assignments": re-evaluates every employee now. Read-only. */
  check(): Observable<EmployeeLeaveCheck> {
    return this.http.post<EmployeeLeaveCheck>(`${BASE}/check`, {});
  }

  /** The Leave Balances tab: every Leave Type the employee is entitled to, per deduction priority. */
  balances(employeeId: number): Observable<EmployeeBalances> {
    return this.http.get<EmployeeBalances>(`${BASE}/${employeeId}/balances`);
  }

  /** The Excel template: every employee, an empty Leave Scheme ID column and a Leave Schemes sheet. */
  importTemplate(): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/import/template`, { observe: 'response', responseType: 'blob' });
  }

  /** Checks a completed template; nothing is saved. */
  /** Employees' legacy schemes as V2 assignments (nothing is saved). */
  previewLegacyConversion(): Observable<LegacyAssignmentPreview> {
    return this.http.get<LegacyAssignmentPreview>(`${BASE}/legacy-conversion/preview`);
  }

  /** The check results as an Excel file; filter: 'scheme', 'notEntitled', 'notConverted' or omitted for everyone. */
  exportLegacyConversion(filter?: string): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/legacy-conversion/export`, {
      params: filter ? { filter } : {},
      observe: 'response',
      responseType: 'blob',
    });
  }

  /** Re-checks on the server and creates every Ready assignment, or none (409 with the new preview when changed). */
  convertLegacy(token: string, operationId?: string): Observable<LegacyAssignmentResult> {
    const headers = operationId ? { [OPERATION_HEADER]: operationId } : undefined;
    return this.http.post<LegacyAssignmentResult>(`${BASE}/legacy-conversion`, { token }, { headers });
  }

  previewImport(file: File): Observable<ImportPreview> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<ImportPreview>(`${BASE}/import/preview`, form);
  }

  /** Imports the Ready rows (all or nothing) if they still match the checked `token`. */
  importFile(file: File, token: string): Observable<ImportResult> {
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('token', token);
    return this.http.post<ImportResult>(`${BASE}/import`, form);
  }

  detail(employeeId: number): Observable<EmployeeAssignmentDetail> {
    return this.http.get<EmployeeAssignmentDetail>(`${BASE}/${employeeId}`);
  }

  history(employeeId: number): Observable<AssignmentHistoryEntry[]> {
    return this.http.get<AssignmentHistoryEntry[]>(`${BASE}/${employeeId}/history`);
  }

  create(employeeId: number, values: AssignmentValues): Observable<EmployeeAssignmentDetail> {
    return this.http.post<EmployeeAssignmentDetail>(`${BASE}/${employeeId}/assignments`, values);
  }

  correct(
    employeeId: number,
    assignmentId: number,
    values: AssignmentValues,
  ): Observable<EmployeeAssignmentDetail> {
    return this.http.put<EmployeeAssignmentDetail>(
      `${BASE}/${employeeId}/assignments/${assignmentId}`,
      values,
    );
  }

  extraHistory(employeeId: number): Observable<ExtraHistoryEntry[]> {
    return this.http.get<ExtraHistoryEntry[]>(`${BASE}/${employeeId}/extras/history`);
  }

  createExtra(employeeId: number, values: ExtraValues): Observable<EmployeeAssignmentDetail> {
    return this.http.post<EmployeeAssignmentDetail>(`${BASE}/${employeeId}/extras`, values);
  }

  correctExtra(
    employeeId: number,
    extraId: number,
    values: ExtraValues,
  ): Observable<EmployeeAssignmentDetail> {
    return this.http.put<EmployeeAssignmentDetail>(
      `${BASE}/${employeeId}/extras/${extraId}`,
      values,
    );
  }

  cancelExtra(
    employeeId: number,
    extraId: number,
    version: number,
    changeReason: string,
  ): Observable<EmployeeAssignmentDetail> {
    return this.http.post<EmployeeAssignmentDetail>(
      `${BASE}/${employeeId}/extras/${extraId}/cancel`,
      { version, changeReason },
    );
  }

  /** Cycle start dates: rows, the Leave Types that can have them, and history. */
  cycleStarts(employeeId: number): Observable<EmployeeCycleStarts> {
    return this.http.get<EmployeeCycleStarts>(`${BASE}/${employeeId}/cycle-starts`);
  }

  createCycleStart(employeeId: number, values: CycleStartValues): Observable<EmployeeCycleStarts> {
    return this.http.post<EmployeeCycleStarts>(`${BASE}/${employeeId}/cycle-starts`, values);
  }

  correctCycleStart(
    employeeId: number,
    id: number,
    values: CycleStartValues & { version: number; changeReason: string },
  ): Observable<EmployeeCycleStarts> {
    return this.http.put<EmployeeCycleStarts>(`${BASE}/${employeeId}/cycle-starts/${id}`, values);
  }

  cancelCycleStart(
    employeeId: number,
    id: number,
    version: number,
    changeReason: string,
  ): Observable<EmployeeCycleStarts> {
    return this.http.post<EmployeeCycleStarts>(`${BASE}/${employeeId}/cycle-starts/${id}/cancel`, {
      version,
      changeReason,
    });
  }

  cancel(
    employeeId: number,
    assignmentId: number,
    version: number,
    changeReason: string,
  ): Observable<EmployeeAssignmentDetail> {
    return this.http.post<EmployeeAssignmentDetail>(
      `${BASE}/${employeeId}/assignments/${assignmentId}/cancel`,
      {
        version,
        changeReason,
      },
    );
  }
}
