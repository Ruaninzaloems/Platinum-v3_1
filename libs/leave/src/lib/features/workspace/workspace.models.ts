/** Contracts of /api/leave/workspace (phase 4) and the approval actions of /api/leave/approvals. */

import { BalanceUnit, LeaveRequestStatus } from '../leave-management/leave-requests/leave-requests.models';
import { AssignmentType, SchemeChangeImpact } from '../leave-management/scheme-changes/scheme-changes.models';

/** BulkUpload: a whole bulk upload file (batch BU-…), approved as one. SchemeChange: an employee's move to another scheme (SC-…). */
export type TransactionType = 'CaptureLeave' | 'SelfService' | 'Adjustment' | 'Encashment' | 'OpeningBalance' | 'BulkUpload' | 'SchemeChange';

export type ProgressTone =
  | 'Draft'
  | 'Pending'
  | 'Approved'
  | 'Declined'
  | 'Cancelled'
  | 'Exception'
  | 'Skipped'
  | 'Automatic'
  | 'Override'
  | 'Info';

export type InboxRelation = 'Action' | 'Override' | 'ViewOnly';
export type AccessLevel = 'None' | 'Limited' | 'Full';
export type RunStatus = 'Pending' | 'Approved' | 'Declined' | 'Cancelled' | 'Superseded';
export type RunOutcome = 'Approved' | 'ApprovedAutomatically' | 'ApprovedByMasterApprover' | 'Declined' | 'DeclinedByMasterApprover';
export type ApprovalMethod = 'Configured' | 'Organogram';
export type StepStatus = 'Waiting' | 'Pending' | 'Unresolved' | 'Approved' | 'Declined' | 'SkippedRequester' | 'SkippedByOverride' | 'Withdrawn';
export type EventType =
  | 'Submitted'
  | 'Superseded'
  | 'PositionsAssigned'
  | 'RoutingException'
  | 'RetryStillUnresolved'
  | 'LevelActivated'
  | 'LevelApproved'
  | 'Declined'
  | 'SkippedRequester'
  | 'MasterApproverApproved'
  | 'MasterApproverDeclined'
  | 'SkippedByOverride'
  | 'TransactionApproved'
  | 'Cancelled'
  | 'TransactionApprovedAutomatically';

export const TRANSACTION_TYPE_LABELS: Record<TransactionType, string> = {
  CaptureLeave: 'Capture Leave (HR)',
  SelfService: 'Request Leave (Self-Service)',
  Adjustment: 'Leave Adjustment',
  Encashment: 'Leave Encashment',
  OpeningBalance: 'Opening Balance',
  BulkUpload: 'Bulk Upload',
  SchemeChange: 'Scheme Change',
};

/** Short labels for chips. */
export const TRANSACTION_TYPE_SHORT: Record<TransactionType, string> = {
  CaptureLeave: 'Leave (HR)',
  SelfService: 'Leave',
  Adjustment: 'Adjustment',
  Encashment: 'Encashment',
  OpeningBalance: 'Opening balance',
  BulkUpload: 'Bulk upload',
  SchemeChange: 'Scheme change',
};

export const RELATION_LABELS: Record<InboxRelation, string> = {
  Action: 'Your action',
  Override: 'Override only',
  ViewOnly: 'View only',
};

export interface PersonRef {
  employeeId: number;
  empCode: string | null;
  name: string;
}

export interface PositionHolding {
  positionId: number;
  description: string;
  holderName: string | null;
  holderIsActing: boolean;
  isVacant: boolean;
  isDisabled: boolean;
  /** The holder's EmpID (null when vacant, and on levels already closed). */
  holderEmployeeId?: number | null;
}

export interface ApprovalProgress {
  stage: string;
  tone: ProgressTone;
  runStatus: RunStatus | null;
  outcome: RunOutcome | null;
  currentLevelNo: number | null;
  levelCount: number;
  currentLevelLabel: string | null;
  currentPositions: PositionHolding[];
}

export interface TransactionListItem {
  transactionType: TransactionType;
  id: number;
  documentNumber: string;
  employee: PersonRef;
  department: string | null;
  division: string | null;
  leaveType: string;
  leaveTypeColor: string | null;
  startDate: string | null;
  endDate: string | null;
  effectiveDate: string | null;
  units: number;
  unit: BalanceUnit;
  status: LeaveRequestStatus;
  createdDate: string;
  submittedDate: string | null;
  progress: ApprovalProgress;
  relation: InboxRelation | null;
  instanceId: number | null;
  instanceVersion: number | null;
  /**
   * The bulk upload batch: set on a batch itself and on each transaction in it (which is decided with the batch). A
   * batch has no single employee: `employee.name` then says how many employees it covers.
   */
  uploadBatchId?: number | null;
  /** A batch: how many transactions it holds. */
  lineCount?: number | null;
  /** A batch: the uploaded file's name. */
  fileName?: string | null;
}

export interface BalanceView {
  leaveTypeId: number;
  leaveType: string;
  unit: BalanceUnit;
  balance: number;
  pending: number;
  available: number;
}

export interface WorkspaceCapabilities {
  isEmployee: boolean;
  canRequestLeave: boolean;
  canCaptureLeave: boolean;
  canAdjust: boolean;
  canViewCalendar: boolean;
  isLeaveSetup: boolean;
  isMasterApprover: boolean;
  holdsApprovalPosition: boolean;
  hasTeam: boolean;
}

/** Leave the employee will lose on forfeitDate unless taken first (GET /api/leave/workspace/forfeit-warnings). */
export interface ForfeitWarning {
  leaveTypeId: number;
  leaveType: string;
  balanceUnit: BalanceUnit;
  units: number;
  forfeitDate: string;
  /** Carried-forward units reaching their expiry date (otherwise the unused balance at a cycle end). */
  isExpiry: boolean;
}

export interface DashboardView {
  me: PersonRef | null;
  myPosition: string | null;
  processingEnabled: boolean;
  capabilities: WorkspaceCapabilities;
  balances: BalanceView[];
  myOpen: TransactionListItem[];
  myRecent: TransactionListItem[];
  awaitingMyActionCount: number;
  awaitingMyAction: TransactionListItem[];
  teamSize: number;
  teamPendingCount: number;
  teamUpcoming: TransactionListItem[];
  exceptionCount: number | null;
}

export interface InboxExceptionItem {
  transaction: TransactionListItem;
  kind: string;
  message: string;
  positionIds: number[];
}

export interface InboxView {
  processingEnabled: boolean;
  capabilities: WorkspaceCapabilities;
  items: TransactionListItem[];
  exceptions: InboxExceptionItem[] | null;
}

export interface TeamMember {
  employee: PersonRef;
  position: string | null;
  department: string | null;
  division: string | null;
  onLeaveToday: boolean;
}

export interface TeamView {
  members: TeamMember[];
  requests: TransactionListItem[];
}

export interface AccessView {
  level: AccessLevel;
  own: boolean;
  approver: boolean;
  approvalChain: boolean;
  hr: boolean;
  masterApprover: boolean;
  manager: boolean;
  setup: boolean;
}

export interface DayView {
  date: string;
  portion: number;
  chargedUnits: number;
  exclusion: 'None' | 'OffDay' | 'PublicHoliday';
  shift: string | null;
  publicHoliday: string | null;
  isActive: boolean;
}

export interface RequestDetail {
  source: 'Hr' | 'SelfService' | 'BulkUpload';
  leaveBaseType: 'WorkingDays' | 'CalendarDays';
  startDate: string;
  endDate: string;
  firstDayIsHalfDay: boolean;
  lastDayIsHalfDay: boolean;
  totalUnits: number;
  unit: BalanceUnit;
  reason: string | null;
  notes: string | null;
  manualDocumentNumber: string | null;
  decisionReason: string | null;
  cancellationReason: string | null;
  days: DayView[];
}

export interface AdjustmentDetail {
  adjustmentType: 'OpeningBalance' | 'Adjustment' | 'Encashment';
  rule: string;
  units: number;
  unit: BalanceUnit;
  effectiveDate: string;
  reason: string | null;
  manualDocumentNumber: string | null;
  decisionReason: string | null;
  cancellationReason: string | null;
}

export interface DocumentView {
  id: number;
  fileName: string;
  description: string | null;
  contentType: string;
  sizeBytes: number;
  uploadedBy: string | null;
  uploadedDate: string;
}

export interface StepView {
  levelNo: number;
  label: string;
  role: 'WorkflowLevel' | 'LeaveRecommender' | 'LeaveApprover';
  status: StepStatus;
  tone: ProgressTone;
  exceptionCode: string | null;
  exceptionMessage: string | null;
  positions: PositionHolding[];
  actionedBy: PersonRef | null;
  actionedVia: string | null;
  actionedAsActing: boolean;
  closedDate: string | null;
  comment: string | null;
}

export interface TimelineEvent {
  id: number;
  eventType: EventType;
  tone: ProgressTone;
  title: string;
  levelNo: number | null;
  actor: PersonRef | null;
  actorUserName: string | null;
  position: string | null;
  isActing: boolean;
  isMasterApprover: boolean;
  detail: string | null;
  comment: string | null;
  occurredAt: string;
}

export interface RoundView {
  instanceId: number;
  version: number;
  roundNo: number;
  method: ApprovalMethod;
  organogramLevels: number | null;
  workflowName: string | null;
  workflowMatch: 'Division' | 'Department' | 'Default' | null;
  status: RunStatus;
  outcome: RunOutcome | null;
  currentLevelNo: number | null;
  submittedDate: string;
  submittedBy: string | null;
  completedDate: string | null;
  steps: StepView[];
  timeline: TimelineEvent[];
}

export interface ActionsView {
  processingEnabled: boolean;
  instanceId: number | null;
  version: number | null;
  canApprove: boolean;
  canDecline: boolean;
  canOverride: boolean;
  canCancel: boolean;
  actingThrough: string | null;
  notice: string | null;
  /** Approved leave not yet started: its final approver or the Leave Master Approver may cancel it. */
  canCancelApproved?: boolean;
}

/** One transaction of a bulk upload batch. */
export interface BatchLineView {
  transactionType: TransactionType;
  id: number;
  documentNumber: string;
  employee: PersonRef;
  description: string;
  startDate: string | null;
  endDate: string | null;
  effectiveDate: string | null;
  units: number;
  unit: BalanceUnit;
  status: LeaveRequestStatus;
}

export type UploadBatchType = 'LeaveRequests' | 'OpeningBalances' | 'Adjustments' | 'Encashments';

export interface BatchDetail {
  uploadType: UploadBatchType;
  fileName: string;
  lineCount: number;
  employeeCount: number;
  comment: string | null;
  uploadedBy: string | null;
  decisionReason: string | null;
  cancellationReason: string | null;
  lines: BatchLineView[];
}

export interface TransactionDetail {
  summary: TransactionListItem;
  access: AccessView;
  request: RequestDetail | null;
  adjustment: AdjustmentDetail | null;
  balances: BalanceView[] | null;
  documents: DocumentView[] | null;
  rounds: RoundView[];
  actions: ActionsView;
  /** A bulk upload batch. A transaction of a batch shows the batch's approval rounds. */
  batch?: BatchDetail | null;
  /** A scheme change: what it changes and, with full access, its impact per Leave Type. */
  schemeChange?: SchemeChangeTransactionDetail | null;
}

export interface SchemeChangeTransactionDetail {
  fromScheme: string | null;
  fromAssignmentType: AssignmentType | null;
  toScheme: string | null;
  toAssignmentType: AssignmentType;
  effectiveDate: string;
  reason: string | null;
  decisionReason: string | null;
  cancellationReason: string | null;
  impact: SchemeChangeImpact | null;
}

export type ApprovalAction = 'approve' | 'decline' | 'override/approve' | 'override/decline' | 'cancel';

/** Status pill class for a progress tone (global .ws-tone-* classes). */
export function toneClass(tone: ProgressTone): string {
  return `ws-tone-${tone.toLowerCase()}`;
}

/** "Clerk (500), held by A. Mokoena (acting)" / "… (vacant)". */
export function holdingText(position: PositionHolding): string {
  const holder = position.isVacant ? 'vacant' : holderText(position);
  return `${position.description}: ${holder}${position.isDisabled ? ' (position disabled)' : ''}`;
}

/** "Name (EmpID)" of a position's holder, with "(acting)" for an acting appointment. */
export function holderText(position: PositionHolding): string {
  const id = position.holderEmployeeId != null ? ` (${position.holderEmployeeId})` : '';
  return `${position.holderName ?? 'unknown'}${id}${position.holderIsActing ? ' (acting)' : ''}`;
}

/** The transaction's period or effective date for lists. */
export function periodText(item: TransactionListItem, format: (iso: string | null) => string): string {
  if (item.startDate) {
    return item.startDate === item.endDate ? format(item.startDate) : `${format(item.startDate)} – ${format(item.endDate)}`;
  }
  return item.effectiveDate ? `Effective ${format(item.effectiveDate)}` : '—';
}
