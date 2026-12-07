import type { ExtrasConfirmation } from '../../../shared/extras-impact';
import type { BalanceUnit, RuleBalance } from '../leave-requests/leave-requests.models';

/** Contracts of /api/leave/employee-schemes (phase 1: read-only). Dates are ISO `yyyy-MM-dd`. */

export type EmploymentStatus = 'Active' | 'NotStarted' | 'Ended' | 'DataError';

export type EmployeeLeaveState = 'NotConfigured' | 'NotEntitled' | 'Assigned' | 'RequiresReview';

export type AssignmentType = 'Scheme' | 'NotEntitled';

export interface ProcessingMode {
  /** True only when AAAA_ConfigSettings `LeaveProcessingVersion` is `V2`. */
  isV2: boolean;
  keyName: string;
  /** The stored value, or null when the key is missing. */
  storedValue: string | null;
}

export interface Reason {
  code: string;
  message: string;
}

export interface Assignment {
  id: number;
  assignmentType: AssignmentType;
  leaveSchemeId: number | null;
  leaveScheme: string | null;
  startDate: string;
  endDate: string | null;
  reason: string | null;
}

export interface ExtraLeaveType {
  id: number;
  leaveTypeId: number;
  leaveType: string;
  startDate: string;
  endDate: string | null;
  reason: string;
  isCurrent: boolean;
  issues: Reason[];
}

export interface EmployeeLeaveItem {
  id: number;
  /** Employee_ID padded to eight digits, as EMS reports show it. */
  employeeNumber: string;
  empCode: string | null;
  fullName: string;
  employmentStatus: EmploymentStatus;
  joiningDate: string | null;
  endDate: string | null;
  gender: string | null;
  employeeType: string | null;
  employeeSubtype: string | null;
  conditionOfServiceId: number | null;
  conditionOfService: string | null;
  /** Rotation pattern: the rotation week's daily shifts, e.g. "Mon–Fri: Normal Working Hours; Sat–Sun: Day Off". */
  shift: string | null;
  shiftRotation: string | null;
  rotationWeek: string | null;
  /** Payroll_Employee.MethodofCommunication as labels ('SMS', 'Print', 'Email'); empty = none. */
  communicationMethods: string[];
  emailAddress: string | null;
  cellNumber: string | null;
  state: EmployeeLeaveState;
  /** The date the state describes; null when employment ended before the V2 start date. */
  evaluationDate: string | null;
  currentAssignment: Assignment | null;
  nextAssignmentStart: string | null;
  /** V2 eligibility is blocked (current scheme no longer valid). Does not stop legacy EMS processing. */
  paused: boolean;
  reasons: Reason[];
  notes: string[];
  extraLeaveTypes: ExtraLeaveType[];
}

export interface SchemeOption {
  id: number;
  description: string;
}

export interface EmployeeLeaveOverview {
  mode: ProcessingMode;
  v2StartDate: string | null;
  today: string;
  employees: EmployeeLeaveItem[];
  schemes: SchemeOption[];
}

export interface EmployeeLeaveSummary {
  employees: number;
  notConfigured: number;
  notEntitled: number;
  assigned: number;
  requiresReview: number;
  paused: number;
  endedBeforeV2Start: number;
  employmentDataErrors: number;
}

export interface EmployeeLeaveCheck {
  checkedAt: string;
  summary: EmployeeLeaveSummary;
  overview: EmployeeLeaveOverview;
}

export const STATE_LABELS: Record<EmployeeLeaveState, string> = {
  NotConfigured: 'Not configured',
  NotEntitled: 'Not entitled',
  Assigned: 'Assigned',
  RequiresReview: 'Requires review',
};

export const EMPLOYMENT_LABELS: Record<EmploymentStatus, string> = {
  Active: 'Active',
  NotStarted: 'Not started',
  Ended: 'Ended',
  DataError: 'Date error',
};

// ---- Employee detail (phase 2) ----

export type AssignmentStatus = 'Active' | 'Superseded' | 'Cancelled';

export interface AssignmentRow {
  id: number;
  version: number;
  assignmentType: AssignmentType;
  leaveSchemeId: number | null;
  leaveScheme: string | null;
  startDate: string;
  endDate: string | null;
  reason: string | null;
  status: AssignmentStatus;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

/** A scheme as offered on the employee page; only Condition of Service matches may be chosen (no override). */
export interface AssignableScheme {
  id: number;
  description: string;
  conditionOfServiceId: number;
  startDate: string;
  endDate: string | null;
  matchesConditionOfService: boolean;
}

export interface EmployeeAssignmentDetail {
  employee: EmployeeLeaveItem;
  assignments: AssignmentRow[];
  schemes: AssignableScheme[];
  mode: ProcessingMode;
  v2StartDate: string | null;
  today: string;
  /** False once V2 balances/transactions exist (or cannot be checked): changes then need the transition workflow. */
  directChangesAllowed: boolean;
  directChangesMessage: string | null;
  schemeLeaveTypes: SchemeLeaveType[];
  extras: ExtraRow[];
  leaveTypeOptions: ExtraLeaveTypeOption[];
}

export interface AssignmentValues {
  assignmentType: AssignmentType;
  leaveSchemeId: number | null;
  startDate: string | null;
  endDate: string | null;
  reason: string | null;
  version?: number;
  changeReason?: string | null;
  confirmation?: ExtrasConfirmation | null;
}

export interface AssignmentHistoryEntry {
  id: number;
  assignmentId: number;
  changeType: 'Created' | 'Updated' | 'Ended' | 'Cancelled';
  effectiveDate: string;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
  changeReason: string | null;
  changes: { field: string; previousValue: string | null; newValue: string | null }[];
}

/** A Leave Type in the employee's current scheme, with its classification colour (hex) and abbreviation. */
export interface SchemeLeaveType {
  leaveTypeId: number;
  description: string;
  abbreviation: string | null;
  color: string | null;
  /** False when the Leave Type is limited to another gender. */
  appliesToEmployee: boolean;
}

/** `yyyy-MM-dd` → `dd/MM/yyyy`, without time-zone conversion. */
export function formatIsoDate(iso: string): string {
  const [year, month, day] = iso.split('-');
  return `${day}/${month}/${year}`;
}

// ---- Additional Leave Types (phase 3) ----

export interface ExtraRow {
  id: number;
  version: number;
  leaveTypeId: number;
  leaveType: string;
  abbreviation: string | null;
  color: string | null;
  startDate: string;
  endDate: string | null;
  reason: string;
  status: AssignmentStatus;
  /** The scheme that provides the Leave Type for a Superseded row. */
  supersededBy: string | null;
  splitFromId: number | null;
  /** Active on the evaluation date. */
  isCurrent: boolean;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

export interface ExtraLeaveTypeOption {
  id: number;
  description: string;
  startDate: string;
  endDate: string | null;
  /** False when limited to another gender (cannot be added). */
  appliesToEmployee: boolean;
  abbreviation: string | null;
  color: string | null;
}

export interface ExtraValues {
  leaveTypeId: number | null;
  startDate: string | null;
  endDate: string | null;
  reason: string | null;
  version?: number;
  changeReason?: string | null;
  confirmation?: ExtrasConfirmation | null;
}

export interface ExtraHistoryEntry {
  id: number;
  extraId: number;
  subject: string;
  changeType: 'Created' | 'Updated' | 'Ended' | 'Cancelled' | 'Superseded';
  effectiveDate: string;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
  changeReason: string | null;
  changes: { field: string; previousValue: string | null; newValue: string | null }[];
}

// ---- Excel import of initial scheme assignments ----

export type ImportRowStatus = 'Ready' | 'Skipped' | 'Error';

export interface ImportPreviewRow {
  /** The spreadsheet row number. */
  rowNumber: number;
  employeeId: number | null;
  employeeName: string | null;
  leaveSchemeId: number | null;
  leaveScheme: string | null;
  startDate: string | null;
  status: ImportRowStatus;
  messages: string[];
}

export interface ImportPreview {
  /** Fingerprint of the Ready rows; sent back with the import. */
  token: string;
  ready: number;
  skipped: number;
  errors: number;
  /** Rows without a Leave Scheme ID (left blank on purpose). */
  ignoredRows: number;
  rows: ImportPreviewRow[];
}

export interface ImportResult {
  imported: number;
  preview: ImportPreview;
}

/** GET /api/leave/employee-schemes/{id}/balances: balances today (approved future leave included, less pending). */
export interface EmployeeBalances {
  leaveStartDate: string | null;
  notices: string[];
  leaveTypes: EmployeeBalanceType[];
}

export interface EmployeeBalanceType {
  id: number;
  description: string;
  balanceUnit: BalanceUnit;
  allowNegativeBalance: boolean;
  negativeBalanceLimit: number | null;
  /** One per deduction priority (Leave Type rule), in deduction order. */
  balances: RuleBalance[];
}

/** One employee in the legacy conversion (Leave Management › Employee Leave Schemes › Convert from legacy). */
export interface LegacyAssignmentRow {
  employeeId: number;
  employeeNumber: string;
  fullName: string;
  conditionOfService: string | null;
  legacyScheme: string | null;
  /** 'Scheme' or 'NotEntitled'; null when the employee cannot be converted. */
  assignmentType: 'Scheme' | 'NotEntitled' | null;
  leaveSchemeId: number | null;
  leaveScheme: string | null;
  startDate: string | null;
  endDate: string | null;
  status: 'Ready' | 'Skipped' | 'Error';
  messages: string[];
}

export interface LegacyAssignmentPreview {
  token: string;
  v2StartDate: string | null;
  readySchemes: number;
  readyNotEntitled: number;
  notConverted: number;
  alreadyAssigned: number;
  left: number;
  rows: LegacyAssignmentRow[];
}

export interface LegacyAssignmentResult {
  converted: number;
  preview: LegacyAssignmentPreview;
}

// ---- Cycle start dates (docs/employment-change-design.md §6) ----------------------------------------------------

/** One cycle start date: the Leave Type's Employee start date cycles restart on startDate. */
export interface CycleStartRow {
  id: number;
  leaveTypeId: number;
  leaveType: string;
  startDate: string;
  source: string;
  reason: string;
  status: 'Active' | 'Cancelled';
  /** Why it can no longer be changed (accruals or cycle ends posted under it), or null. */
  lockedReason: string | null;
  version: number;
  createdBy: string | null;
  createdDate: string;
  modifiedBy: string | null;
  modifiedDate: string | null;
}

/** A Leave Type that can have cycle start dates; a new date must be after postedUntil. */
export interface CycleStartOption {
  leaveTypeId: number;
  description: string;
  cycleLengthMonths: number;
  postedUntil: string | null;
}

export interface CycleStartHistoryEntry {
  id: number;
  cycleStartId: number;
  changeType: 'Created' | 'Updated' | 'Cancelled';
  leaveType: string;
  startDate: string;
  reason: string;
  status: string;
  changeReason: string | null;
  changedBy: string | null;
  changedDate: string;
}

export interface EmployeeCycleStarts {
  employeeId: number;
  joiningDate: string | null;
  rows: CycleStartRow[];
  options: CycleStartOption[];
  history: CycleStartHistoryEntry[];
}

export interface CycleStartValues {
  leaveTypeId: number | null;
  startDate: string | null;
  reason: string;
}
