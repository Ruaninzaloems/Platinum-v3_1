import { HttpClient, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { OPERATION_HEADER } from '../../../core/operation-progress';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/legacy-conversion/opening-balances`;

/** HR's choice for a negative legacy balance; nothing is loaded for 'None'. */
export type NegativeDecision = 'None' | 'Load' | 'LeaveOut';

export type OpeningBalanceStatus = 'Ready' | 'NeedsDecision' | 'LeftOut' | 'NotConverted';

export interface NegativeChoice {
  employeeId: number;
  legacyLeaveTypeId: number;
  decision: NegativeDecision;
}

export interface OpeningBalanceRow {
  rowNumber: number;
  employeeId: number;
  employeeNumber: string;
  fullName: string;
  legacyLeaveTypeId: number;
  legacyLeaveType: string;
  leaveType: string | null;
  rule: string | null;
  /** Balance at the close of the day before the Leave Start Date (Leave Register method). */
  units: number;
  startDateUnits: number;
  differs: boolean;
  status: OpeningBalanceStatus;
  decision: NegativeDecision;
  messages: string[];
}

export interface OpeningBalancePreview {
  token: string;
  leaveStartDate: string;
  asAt: string;
  ready: number;
  readyUnits: number;
  needsDecision: number;
  leftOut: number;
  notConverted: number;
  differs: number;
  zeroBalances: number;
  genderExcluded: number;
  left: number;
  /** Why the balances cannot be loaded now (e.g. no active default Bulk Upload workflow); null when they can. */
  loadBlocker: string | null;
  rows: OpeningBalanceRow[];
}

export interface OpeningBalanceResult {
  loaded: number;
  uploadBatchId: number | null;
  batchNumber: string | null;
  approvedAutomatically: boolean;
  preview: OpeningBalancePreview;
}

/** Legacy leave balances → V2 opening balances, loaded as one opening-balance bulk upload batch. */
@Injectable({ providedIn: 'root' })
export class LegacyOpeningBalancesService {
  private readonly http = inject(HttpClient);

  preview(decisions: NegativeChoice[]): Observable<OpeningBalancePreview> {
    return this.http.post<OpeningBalancePreview>(`${BASE}/preview`, { decisions });
  }

  export(decisions: NegativeChoice[], filter?: string): Observable<HttpResponse<Blob>> {
    return this.http.post(`${BASE}/export`, { decisions, filter: filter ?? null }, { observe: 'response', responseType: 'blob' });
  }

  /** @param operationId names the request so its progress can be polled (it takes minutes for thousands of balances). */
  convert(token: string, decisions: NegativeChoice[], operationId?: string): Observable<OpeningBalanceResult> {
    const headers = operationId ? { [OPERATION_HEADER]: operationId } : undefined;
    return this.http.post<OpeningBalanceResult>(BASE, { token, decisions }, { headers });
  }
}
