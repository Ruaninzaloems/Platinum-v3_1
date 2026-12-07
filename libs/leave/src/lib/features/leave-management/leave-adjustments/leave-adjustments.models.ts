/**
 * Contracts of /api/leave/adjustments (Leave Management › Leave Adjustments). Dates are ISO yyyy-MM-dd; enums are
 * strings. Units are signed: positive adds to the balance, negative removes.
 */
import { BalanceUnit, CaptureContext, LeaveRequestStatus, RuleBalance, STATUS_LABELS, TransactionActions } from '../leave-requests/leave-requests.models';

export type LeaveAdjustmentType = 'OpeningBalance' | 'Adjustment' | 'Encashment';
export type LeaveAdjustmentSource = 'Page' | 'BulkUpload';

export const ADJUSTMENT_TYPE_LABELS: Record<LeaveAdjustmentType, string> = {
  OpeningBalance: 'Opening Balance',
  Adjustment: 'Adjustment',
  Encashment: 'Encashment',
};

export interface AdjustmentContext {
  context: CaptureContext;
  /** The user holds Capture Opening Balances (3310). */
  mayCaptureOpeningBalances: boolean;
}

/** The adjustment form as sent to the API. */
export interface LeaveAdjustmentValues {
  adjustmentType: LeaveAdjustmentType | null;
  leaveTypeId: number | null;
  leaveTypeRuleId: number | null;
  units: number | null;
  effectiveDate: string | null;
  reason: string;
  manualDocumentNumber: string;
}

export interface AdjustmentPreview {
  canSave: boolean;
  /** Field errors keyed by camelCase field; "" is the whole adjustment. */
  errors: Record<string, string[]>;
  warnings: string[];
  balances: RuleBalance[];
  targetRuleId: number | null;
  /** The chosen deduction priority's available balance. */
  currentBalance: number | null;
  newBalance: number | null;
}

export interface LeaveAdjustment {
  id: number;
  /** LA-{id}. */
  documentNumber: string;
  version: number;
  employeeId: number;
  adjustmentType: LeaveAdjustmentType;
  leaveTypeId: number;
  leaveTypeRuleId: number;
  units: number;
  balanceUnit: BalanceUnit;
  effectiveDate: string;
  reason: string;
  manualDocumentNumber: string | null;
  source: LeaveAdjustmentSource;
  status: LeaveRequestStatus;
  decisionBy: string | null;
  decisionDate: string | null;
  decisionReason: string | null;
  /** User_ID of the capturer: only they cancel a draft (V3 §44). */
  capturedById: number;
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

export interface LeaveAdjustmentSummary {
  id: number;
  employeeId: number;
  empCode: string | null;
  employeeName: string;
  leaveTypeId: number;
  leaveType: string;
  leaveTypeColor: string | null;
  /** The deduction priority's description. */
  rule: string;
  adjustmentType: LeaveAdjustmentType;
  units: number;
  balanceUnit: BalanceUnit;
  effectiveDate: string;
  status: LeaveRequestStatus;
  manualDocumentNumber: string | null;
  createdDate: string;
}

export interface LeaveAdjustmentHistoryItem {
  changeType: string;
  status: LeaveRequestStatus;
  adjustmentType: LeaveAdjustmentType;
  leaveTypeId: number;
  leaveTypeRuleId: number;
  units: number;
  effectiveDate: string;
  reason: string;
  manualDocumentNumber: string | null;
  comment: string | null;
  changedBy: string | null;
  changedDate: string;
}

/** Every type, opening balances included, follows the approval workflow: shown by its status. */
export function adjustmentStatusLabel(adjustment: { adjustmentType: LeaveAdjustmentType; status: LeaveRequestStatus }): string {
  return STATUS_LABELS[adjustment.status];
}

/** "+2.00" / "-1.50". */
export function signedUnits(units: number): string {
  return `${units > 0 ? '+' : ''}${units.toFixed(2)}`;
}
