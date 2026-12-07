import { HistoryFieldChange, LeaveBaseType, BalanceUnit } from '../types/leave-types.models';

/**
 * Contracts of /api/leave/schemes. A scheme holds only a description, validity dates and its Leave Types (no employee
 * classification fields: a deliberate departure from V3). Dates are ISO `yyyy-MM-dd`; a null endDate is open-ended.
 */

export type ValidityStatus = 'Active' | 'Future' | 'Ended';

export interface LeaveSchemeListItem {
  id: number;
  description: string;
  conditionOfServiceId: number;
  conditionOfService: string | null;
  startDate: string;
  endDate: string | null;
  status: ValidityStatus;
  /** Leave Types linked and in effect today. */
  currentLeaveTypeCount: number;
  linkCount: number;
}

/** A Leave Type as offered on the scheme page; the summaries describe the rules the scheme inherits unchanged. */
export interface LeaveTypeOption {
  id: number;
  description: string;
  leaveBaseType: LeaveBaseType;
  balanceUnit: BalanceUnit;
  startDate: string;
  endDate: string | null;
  isActive: boolean;
  accrualSummary: string;
  forfeitSummary: string;
}

export interface SchemeLink {
  id: number;
  leaveTypeId: number;
  startDate: string;
  endDate: string | null;
  status: ValidityStatus;
  hasTakenEffect: boolean;
  /** End date the link gets if removed today (only used when it has taken effect). */
  removalEndDate: string;
}

export interface LeaveScheme {
  id: number;
  /** Optimistic-concurrency token; moves on with every scheme or link change. */
  version: number;
  description: string;
  /** Payroll_ConditionOfService.ConditionOfService_ID. */
  conditionOfServiceId: number;
  startDate: string;
  endDate: string | null;
  status: ValidityStatus;
  links: SchemeLink[];
  /** The effective date the server records for changes made now. */
  today: string;
  /** False until employee assignments, balances and transactions can be checked (employee phase). */
  usageChecksAvailable: boolean;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

/** A link in a save request: id null adds a Leave Type; remove=true removes an existing one. */
export interface SchemeLinkValues {
  id: number | null;
  leaveTypeId: number;
  startDate: string | null;
  endDate: string | null;
  remove: boolean;
}

export interface LeaveSchemeValues {
  description: string;
  conditionOfServiceId: number | null;
  startDate: string | null;
  endDate: string | null;
  links: SchemeLinkValues[];
}

export interface SchemeHistoryEntry {
  key: string;
  /** "Scheme" for header changes, "LeaveType" for a Leave Type added, changed or removed. */
  source: 'Scheme' | 'LeaveType';
  changeType: string;
  effectiveDate: string;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
  leaveTypeId: number | null;
  leaveType: string | null;
  changes: HistoryFieldChange[];
}

/** Latest of today, the scheme start and the Leave Type start (ISO dates compare as strings). */
export function defaultLinkStart(
  today: string,
  schemeStart: string,
  leaveTypeStart: string,
): string {
  return [today, schemeStart, leaveTypeStart].sort().at(-1)!;
}

/** Earliest of the scheme end and the Leave Type end; null when both are open-ended. */
export function defaultLinkEnd(
  schemeEnd: string | null,
  leaveTypeEnd: string | null,
): string | null {
  const ends = [schemeEnd, leaveTypeEnd].filter((end): end is string => end !== null).sort();
  return ends[0] ?? null;
}

/** A row of Payroll_ConditionOfService. */
export interface ConditionOfService {
  id: number;
  code: string;
  description: string;
  /** "Code – Description". */
  name: string;
  enabled: boolean;
  startDate: string;
  endDate: string | null;
}
