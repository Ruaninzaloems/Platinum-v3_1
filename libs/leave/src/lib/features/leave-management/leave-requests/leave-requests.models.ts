/**
 * Contracts of /api/leave/capture (Capture Leave (HR)) and /api/leave/self-service (Request Leave (Self-Service)).
 * Dates are ISO yyyy-MM-dd; enums are strings.
 */

/** Which page: HR captures for any employee; Self-Service is always the signed-in user's own employee. */
export type CaptureMode = 'hr' | 'self';

export type LeaveRequestStatus =
  | 'Draft'
  | 'Submitted'
  | 'Approved'
  | 'Declined'
  | 'Cancelled'
  | 'CancellationRequested';

export type LeaveRequestSource = 'Hr' | 'SelfService' | 'BulkUpload';
export type BalanceUnit = 'Days' | 'Hours';
export type LeaveBaseType = 'WorkingDays' | 'CalendarDays';
export type DayExclusion = 'None' | 'OffDay' | 'PublicHoliday';

export const STATUS_LABELS: Record<LeaveRequestStatus, string> = {
  Draft: 'Draft',
  Submitted: 'Awaiting Approval',
  Approved: 'Approved',
  Declined: 'Declined',
  Cancelled: 'Cancelled',
  CancellationRequested: 'Cancellation Requested',
};

export const STATUS_CLASSES: Record<LeaveRequestStatus, string> = {
  Draft: 'status-draft',
  Submitted: 'status-pending',
  Approved: 'status-active',
  Declined: 'status-locked',
  Cancelled: 'status-locked',
  CancellationRequested: 'status-pending',
};

export const SOURCE_LABELS: Record<LeaveRequestSource, string> = {
  Hr: 'Capture Leave (HR)',
  SelfService: 'Self-Service',
  BulkUpload: 'Bulk Upload',
};

export const EXCLUSION_LABELS: Record<DayExclusion, string> = {
  None: '',
  OffDay: 'Off day',
  PublicHoliday: 'Public holiday',
};

export interface CaptureEmployeeOption {
  id: number;
  empCode: string | null;
  fullName: string;
  endDate: string | null;
}

export interface EntitlementPeriod {
  leaveTypeId: number;
  startDate: string;
  endDate: string;
  leaveSchemeId: number | null;
  extraLeaveTypeId: number | null;
}

export interface ReasonChoice {
  id: number;
  description: string;
}

export interface RuleBalance {
  leaveTypeRuleId: number;
  deductionPriority: number;
  description: string;
  ruleStartDate: string;
  ruleEndDate: string;
  opening: number;
  accrued: number;
  carriedForward: number;
  adjusted: number;
  taken: number;
  forfeited: number;
  encashed: number;
  pending: number;
  balance: number;
  available: number;
}

export interface CaptureLeaveType {
  id: number;
  description: string;
  leaveBaseType: LeaveBaseType;
  includePublicHolidays: boolean;
  balanceUnit: BalanceUnit;
  allowNegativeBalance: boolean;
  negativeBalanceLimit: number | null;
  documentRequired: boolean;
  allowEncashment: boolean;
  minEncashment: number | null;
  maxEncashment: number | null;
  entitlement: EntitlementPeriod[];
  reasons: ReasonChoice[];
  balances: RuleBalance[];
}

export interface CaptureContext {
  employee: {
    id: number;
    empCode: string | null;
    fullName: string;
    joiningDate: string | null;
    endDate: string | null;
    shift: string | null;
    shiftRotation: string | null;
  };
  v2ProcessingActive: boolean;
  leaveStartDate: string | null;
  leaveTypes: CaptureLeaveType[];
  notices: string[];
}

/** The capture form as sent to the API. */
export interface LeaveRequestValues {
  leaveTypeId: number | null;
  startDate: string | null;
  endDate: string | null;
  firstDayIsHalfDay: boolean;
  lastDayIsHalfDay: boolean;
  leaveReasonId: number | null;
  manualDocumentNumber: string;
  notes: string;
}

export interface PreviewDay {
  date: string;
  shiftName: string | null;
  scheduledHours: number | null;
  isWorkingDay: boolean | null;
  publicHoliday: string | null;
  portion: number;
  chargedUnits: number;
  exclusion: DayExclusion;
}

export interface PreviewAllocation {
  date: string;
  leaveTypeRuleId: number;
  units: number;
  isNegative: boolean;
}

export interface CapturePreview {
  canSave: boolean;
  /** Field errors keyed by camelCase field; "" is the whole request. */
  errors: Record<string, string[]>;
  warnings: string[];
  totalUnits: number | null;
  balanceUnit: BalanceUnit | null;
  days: PreviewDay[];
  allocations: PreviewAllocation[];
  shortfall: number;
  balances: RuleBalance[];
  /** The Leave Type's document rules (V3 §8) make a supporting document mandatory for this request. */
  documentRequired: boolean;
  documentRequirementReason: string | null;
}

/** V3 §8 validation message when a mandatory document is missing (same text as the API). */
export const DOCUMENT_MISSING_MESSAGE =
  'A supporting document is required based on the Leave Type document configuration.';

/** Mirrors the API's default upload limits (LeaveDocuments options) so files are checked before they are queued. */
export const UPLOAD_RULES = {
  maxBytes: 10 * 1024 * 1024,
  extensions: ['.pdf', '.jpg', '.jpeg', '.png', '.tif', '.tiff', '.doc', '.docx', '.xls', '.xlsx'],
};

/** A file chosen on a new request; uploaded right after the draft is saved. */
export interface QueuedDocument {
  file: File;
  description: string;
}

export interface LeaveRequestDay {
  date: string;
  isActive: boolean;
  shiftName: string | null;
  scheduledHours: number | null;
  publicHoliday: string | null;
  portion: number;
  chargedUnits: number;
  exclusion: DayExclusion;
}

export interface LeaveRequest {
  /** Also the system Document Number. */
  id: number;
  version: number;
  employeeId: number;
  leaveTypeId: number;
  source: LeaveRequestSource;
  status: LeaveRequestStatus;
  startDate: string;
  endDate: string;
  firstDayIsHalfDay: boolean;
  lastDayIsHalfDay: boolean;
  leaveReasonId: number | null;
  leaveReasonDescription: string | null;
  manualDocumentNumber: string | null;
  notes: string | null;
  leaveBaseType: LeaveBaseType;
  includePublicHolidays: boolean;
  balanceUnit: BalanceUnit;
  totalUnits: number;
  days: LeaveRequestDay[];
  capturedBy: string | null;
  createdDate: string;
  modifiedBy: string | null;
  modifiedDate: string | null;
  cancelledBy: string | null;
  cancelledDate: string | null;
  cancellationReason: string | null;
  /** What the user may do now (the API enforces the same rules). */
  actions?: TransactionActions | null;
}

/** What the user may do with a saved transaction now. */
export interface TransactionActions {
  canSubmit: boolean;
  /** A draft, or a submitted transaction before its first approval by a person (it is then resubmitted). */
  canEdit: boolean;
  canCancel: boolean;
  /** Approved leave not yet started, for its final approver or the Leave Master Approver. */
  canCancelApproved: boolean;
  processingEnabled: boolean;
  notice: string | null;
}

export interface LeaveRequestSummary {
  id: number;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  leaveTypeId: number;
  leaveType: string;
  /** The leave classification's EMS calendar colour, e.g. "#3CB371". */
  leaveTypeColor: string | null;
  source: LeaveRequestSource;
  status: LeaveRequestStatus;
  startDate: string;
  endDate: string;
  totalUnits: number;
  balanceUnit: BalanceUnit;
  manualDocumentNumber: string | null;
  createdBy: number;
  createdDate: string;
}

export interface LeaveRequestHistoryItem {
  changeType: string;
  status: LeaveRequestStatus;
  leaveTypeId: number;
  startDate: string;
  endDate: string;
  totalUnits: number;
  comment: string | null;
  changedBy: string | null;
  changedDate: string;
}

export interface LeaveDocument {
  id: number;
  fileName: string;
  description: string | null;
  contentType: string;
  sizeBytes: number;
  replacesDocumentId: number | null;
  uploadedBy: string | null;
  uploadedDate: string;
}

/** "4.5 days" / "8 hours". */
export function formatUnits(units: number | null | undefined, unit: BalanceUnit | null | undefined): string {
  if (units === null || units === undefined) {
    return '—';
  }
  const value = Number.isInteger(units) ? String(units) : units.toFixed(2).replace(/0+$/, '').replace(/\.$/, '');
  const word = unit === 'Hours' ? 'hour' : 'day';
  return `${value} ${word}${units === 1 ? '' : 's'}`;
}

/** yyyy-MM-dd → dd/MM/yyyy. */
export function formatIsoDate(iso: string | null | undefined): string {
  if (!iso) {
    return '—';
  }
  const [year, month, day] = iso.slice(0, 10).split('-');
  return `${day}/${month}/${year}`;
}
