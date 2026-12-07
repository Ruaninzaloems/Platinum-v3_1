import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/accrual-runs`;

export type AccrualRunStatus = 'Detected' | 'Processing' | 'Completed' | 'CompletedWithErrors' | 'Failed';
export type AccrualOutcome = 'Posted' | 'Capped' | 'Skipped' | 'Failed';
export type AccrualKind = 'OnceOff' | 'Yearly' | 'Monthly' | 'DaysWorked' | 'HoursWorked';

export const RUN_STATUS_LABELS: Record<AccrualRunStatus, string> = {
  Detected: 'Waiting',
  Processing: 'Processing',
  Completed: 'Completed',
  CompletedWithErrors: 'Completed with errors',
  Failed: 'Failed',
};

export const OUTCOME_LABELS: Record<AccrualOutcome, string> = {
  Posted: 'Posted',
  Capped: 'At max accumulation',
  Skipped: 'Skipped',
  Failed: 'Failed',
};

export const KIND_LABELS: Record<AccrualKind, string> = {
  OnceOff: 'Once Off',
  Yearly: 'Yearly',
  Monthly: 'Monthly',
  DaysWorked: 'Days Worked',
  HoursWorked: 'Hours Worked',
};

/** One accrual run: an EMS final run of a pay period (GET /api/leave/accrual-runs). */
export interface AccrualRun {
  id: number;
  periodId: number;
  cycleId: number;
  cycleName: string;
  periodStart: string;
  periodEnd: string;
  emsProcessedDate: string | null;
  status: AccrualRunStatus;
  detectedAt: string;
  startedAt: string | null;
  /** The user who pressed Process now, or "Automatic". */
  startedBy: string | null;
  completedAt: string | null;
  employeeCount: number;
  postedLineCount: number;
  skippedLineCount: number;
  failedLineCount: number;
  errorMessage: string | null;
  version: number;
  canProcess: boolean;
  waitingFor: string | null;
}

export interface AccrualRunList {
  workerEnabled: boolean;
  runs: AccrualRun[];
}

/** What a run posted (or would post, in a preview) for one employee and rule, or why it skipped. */
export interface AccrualLine {
  id: number | null;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  leaveTypeId: number | null;
  leaveType: string | null;
  leaveTypeRuleId: number | null;
  kind: AccrualKind | null;
  keyDate: string | null;
  effectiveDate: string | null;
  cycleStartDate: string | null;
  outcome: AccrualOutcome;
  skipReason: string | null;
  message: string;
  serviceUnit: 'Months' | 'Years' | null;
  serviceCompleted: number | null;
  proRataFactor: number | null;
  maxAccumulation: number | null;
  balanceBefore: number | null;
  calculatedUnits: number | null;
  postedUnits: number | null;
  /** Days and Hours Worked: the hours or days worked the accrual was calculated from. */
  unitsWorked: number | null;
}

export interface AccrualRunDetail {
  run: AccrualRun;
  lines: AccrualLine[];
}

export interface AccrualPreview {
  run: AccrualRun;
  employeeCount: number;
  lines: AccrualLine[];
}

@Injectable({ providedIn: 'root' })
export class AccrualRunService {
  private readonly http = inject(HttpClient);

  list(): Observable<AccrualRunList> {
    return this.http.get<AccrualRunList>(BASE);
  }

  detect(): Observable<{ added: number }> {
    return this.http.post<{ added: number }>(`${BASE}/detect`, {});
  }

  get(id: number): Observable<AccrualRunDetail> {
    return this.http.get<AccrualRunDetail>(`${BASE}/${id}`);
  }

  preview(id: number): Observable<AccrualPreview> {
    return this.http.post<AccrualPreview>(`${BASE}/${id}/preview`, {});
  }

  process(id: number, version: number): Observable<AccrualRun> {
    return this.http.post<AccrualRun>(`${BASE}/${id}/process`, { version });
  }
}

/**
 * How one leave cycle of one rule was closed (GET /api/leave/accrual-runs/cycle-ends), or, in a preview, how it would
 * be closed now: forfeitedBefore and expiredBefore are what the line it replaces posted (null when it is new).
 */
export interface CycleEnd {
  id: number | null;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  leaveTypeId: number;
  leaveType: string | null;
  leaveTypeRuleId: number;
  rule: string | null;
  cycleStartDate: string;
  cycleEndDate: string;
  allowCarryForward: boolean;
  maxCarryForward: number | null;
  carryForwardExpiryDays: number | null;
  carryForwardBalanceThreshold: number | null;
  remaining: number;
  carried: number;
  expiryDate: string | null;
  usedFromCarried: number;
  forfeited: number;
  forfeitDate: string;
  expired: number;
  expiryForfeitDate: string | null;
  forfeitedBefore: number | null;
  expiredBefore: number | null;
  createdAt: string | null;
}

export interface CycleEndProcessResult {
  employees: number;
  changed: number;
  failed: number;
  failures: string[];
}

@Injectable({ providedIn: 'root' })
export class CycleEndService {
  private readonly http = inject(HttpClient);

  list(): Observable<CycleEnd[]> {
    return this.http.get<CycleEnd[]>(`${BASE}/cycle-ends`);
  }

  preview(): Observable<CycleEnd[]> {
    return this.http.post<CycleEnd[]>(`${BASE}/cycle-ends/preview`, {});
  }

  process(): Observable<CycleEndProcessResult> {
    return this.http.post<CycleEndProcessResult>(`${BASE}/cycle-ends/process`, {});
  }
}

export type TerminationOutcome = 'Encashed' | 'Forfeited' | 'WrittenOff';

/** A rule's balance closed at termination; in a preview, `id` is the stored line it replaces. */
export interface Termination {
  id: number | null;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  leaveTypeId: number;
  leaveType: string | null;
  leaveTypeRuleId: number;
  rule: string | null;
  balanceUnit: 'Days' | 'Hours' | null;
  /** The EMS end date: the last day employed. */
  terminationDate: string;
  /** The ledger date: the day after the termination date. */
  entryDate: string;
  outcome: TerminationOutcome;
  balance: number;
  postedUnits: number;
  /** Entries dated after the termination date, not counted (for review). */
  laterUnits: number;
  postedBefore: number | null;
  /** Preview only: the line would be reversed with nothing posted in its place. */
  removed: boolean;
  createdAt: string | null;
}

/** Leave Management › Accrual Runs › Terminations (/api/leave/accrual-runs/terminations). */
@Injectable({ providedIn: 'root' })
export class TerminationService {
  private readonly http = inject(HttpClient);

  list(): Observable<Termination[]> {
    return this.http.get<Termination[]>(`${BASE}/terminations`);
  }

  preview(): Observable<Termination[]> {
    return this.http.post<Termination[]>(`${BASE}/terminations/preview`, {});
  }

  process(): Observable<CycleEndProcessResult> {
    return this.http.post<CycleEndProcessResult>(`${BASE}/terminations/process`, {});
  }
}
