/** Contracts of /api/leave/scheme-changes (Change Scheme, permission 3315; docs/employment-change-design.md §4). */

import { BalanceUnit, LeaveRequestStatus } from '../leave-requests/leave-requests.models';

export type AssignmentType = 'Scheme' | 'NotEntitled';
export type SchemeChangeTypeGroup = 'Continuing' | 'Ending' | 'New';
export type SchemeChangeAction = 'Transfer' | 'Forfeit' | 'Encash';
export type SchemeChangeOutcome = 'Transferred' | 'Forfeited' | 'Encashed' | 'WrittenOff';
export type SchemeChangeChangeType = 'Created' | 'Updated' | 'Submitted' | 'Approved' | 'Declined' | 'Cancelled';

export const ACTION_LABELS: Record<SchemeChangeAction, string> = {
  Transfer: 'Transfer',
  Forfeit: 'Forfeit',
  Encash: 'Encash',
};

export const OUTCOME_LABELS: Record<SchemeChangeOutcome, string> = {
  Transferred: 'Transferred',
  Forfeited: 'Forfeited',
  Encashed: 'Encashed',
  WrittenOff: 'Written off (negative)',
};

export const GROUP_LABELS: Record<SchemeChangeTypeGroup, string> = {
  Continuing: 'Carries on',
  Ending: 'Ends',
  New: 'New',
};

/** One rule of an ending type: the balance on the day before the effective date and what closes it. */
export interface SchemeChangeRuleBalance {
  leaveTypeRuleId: number;
  rule: string;
  balance: number;
  outcome: SchemeChangeOutcome | null;
  posted: boolean;
}

export interface SchemeChangeTypeView {
  leaveTypeId: number;
  leaveType: string;
  balanceUnit: BalanceUnit;
  group: SchemeChangeTypeGroup;
  action: SchemeChangeAction | null;
  targetLeaveTypeId: number | null;
  targetLeaveType: string | null;
  cycleStartDate: string | null;
  /** The type starts its cycles on the employee's start date, so a cycle start date applies. */
  usesCycleStartDate: boolean;
  balances: SchemeChangeRuleBalance[];
  /** Types of the new entitlement this ending type's balance may be transferred to. */
  transferTargets: number[];
}

export interface FieldError {
  field: string;
  message: string;
}

export interface BlockingTransaction {
  documentNumber: string;
  leaveTypeId: number;
  startDate: string;
  endDate: string;
  status: LeaveRequestStatus;
}

export interface SchemeChangeImpact {
  employeeId: number;
  fromAssignmentId: number | null;
  fromAssignmentType: AssignmentType | null;
  fromLeaveSchemeId: number | null;
  fromScheme: string | null;
  fromStartDate: string | null;
  types: SchemeChangeTypeView[];
  blockingTransactions: BlockingTransaction[];
  errors: FieldError[];
  /** The balances may still change (not posted yet, or the payroll period of the change not processed). */
  estimated: boolean;
}

export interface SchemeChangeSchemeOption {
  id: number;
  description: string;
  startDate: string;
  endDate: string | null;
  /** Only schemes for the employee's current Condition of Service can be chosen. */
  matchesConditionOfService: boolean;
}

export interface SchemeChangeStart {
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  conditionOfService: string | null;
  joiningDate: string | null;
  endDate: string | null;
  impact: SchemeChangeImpact;
  schemes: SchemeChangeSchemeOption[];
  /** The employee's Draft or Submitted change: only one may be open. */
  openSchemeChangeId: number | null;
}

export interface SchemeChangeDecision {
  leaveTypeId: number;
  typeGroup: SchemeChangeTypeGroup;
  action: SchemeChangeAction | null;
  targetLeaveTypeId: number | null;
  cycleStartDate: string | null;
}

export interface SchemeChange {
  id: number;
  documentNumber: string;
  version: number;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  fromAssignmentId: number;
  toAssignmentType: AssignmentType;
  toLeaveSchemeId: number | null;
  toScheme: string | null;
  effectiveDate: string;
  reason: string;
  status: LeaveRequestStatus;
  newAssignmentId: number | null;
  submittedDate: string | null;
  decisionDate: string | null;
  decisionReason: string | null;
  cancelledDate: string | null;
  cancellationReason: string | null;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  decisions: SchemeChangeDecision[];
  impact: SchemeChangeImpact;
  mayEdit: boolean;
  maySubmit: boolean;
  mayCancel: boolean;
}

export interface SchemeChangeSummary {
  id: number;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  toAssignmentType: AssignmentType;
  toLeaveSchemeId: number | null;
  toScheme: string | null;
  fromLeaveSchemeId: number | null;
  fromScheme: string | null;
  effectiveDate: string;
  status: LeaveRequestStatus;
  createdBy: number;
  createdDate: string;
}

export interface SchemeChangeHistoryEntry {
  id: number;
  changeType: SchemeChangeChangeType;
  status: LeaveRequestStatus;
  toAssignmentType: AssignmentType;
  toLeaveSchemeId: number | null;
  effectiveDate: string;
  reason: string;
  decisions: string | null;
  changeReason: string | null;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

/** A decision as sent: null action means the default. */
export interface SchemeChangeDecisionInput {
  leaveTypeId: number;
  action: SchemeChangeAction | null;
  targetLeaveTypeId: number | null;
  cycleStartDate: string | null;
}

export interface SchemeChangeValues {
  toAssignmentType: AssignmentType | null;
  toLeaveSchemeId: number | null;
  effectiveDate: string | null;
  reason: string | null;
  decisions: SchemeChangeDecisionInput[];
}

/** "SC-12" for a list. */
export function documentNumber(id: number): string {
  return `SC-${id}`;
}
