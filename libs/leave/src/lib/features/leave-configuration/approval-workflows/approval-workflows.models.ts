/** Contracts of /api/leave/approval-workflows (permission 3300, Leave Setup). */

/** BulkUpload: a whole bulk upload file, approved as one (Configured method, default workflow only). */
export type TransactionType = 'CaptureLeave' | 'SelfService' | 'Adjustment' | 'Encashment' | 'OpeningBalance' | 'BulkUpload' | 'SchemeChange';

/** A bulk upload batch has no single employee: no organogram, and only the default workflow applies. */
export function isBatchType(type: TransactionType): boolean {
  return type === 'BulkUpload';
}

export type ApprovalMethod = 'Configured' | 'Organogram';

export const METHOD_LABELS: Record<ApprovalMethod, string> = {
  Configured: 'Configured workflow',
  Organogram: 'Organogram',
};

export const MAX_LEVELS = 4;

export interface ApprovalSetup {
  method: ApprovalMethod;
  organogramLevels: number | null;
  version: number;
  lastChanged: string;
}

export interface WorkflowReference {
  id: number;
  name: string;
}

export interface TransactionTypeView {
  transactionType: TransactionType;
  label: string;
  /** Null until a method has been chosen for the type. */
  setup: ApprovalSetup | null;
  activeDefault: WorkflowReference | null;
  workflowCount: number;
  activeCount: number;
}

export interface WorkflowListItem {
  id: number;
  version: number;
  transactionType: TransactionType;
  transactionTypeLabel: string;
  name: string;
  departmentId: number | null;
  divisionId: number | null;
  scope: string;
  isActive: boolean;
  levelCount: number;
  positionCount: number;
  lastChanged: string;
}

export interface OrganisationOption {
  id: number;
  name: string;
  departmentId: number | null;
  enabled: boolean;
}

export interface ApprovalOverview {
  transactionTypes: TransactionTypeView[];
  workflows: WorkflowListItem[];
  departments: OrganisationOption[];
  divisions: OrganisationOption[];
}

/** A level position with who holds it today (an active acting employee replaces the incumbent). */
export interface LevelPosition {
  positionId: number;
  description: string;
  isActive: boolean;
  holderName: string | null;
  holderIsActing: boolean;
  isVacant: boolean;
}

export interface LevelView {
  levelNo: number;
  positions: LevelPosition[];
}

export interface WorkflowDetail {
  id: number;
  version: number;
  transactionType: TransactionType;
  transactionTypeLabel: string;
  name: string;
  departmentId: number | null;
  divisionId: number | null;
  scope: string;
  isActive: boolean;
  /** The active default of a type whose method is Configured: it cannot be deactivated or moved to another scope. */
  isDefaultInUse: boolean;
  /** Inactive and never routed an approval: the transaction can still change. */
  canChangeTransactionType: boolean;
  levels: LevelView[];
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

export interface WorkflowRequest {
  version: number | null;
  transactionType: TransactionType;
  name: string;
  departmentId: number | null;
  divisionId: number | null;
  levels: { levelNo: number; positionIds: number[] }[];
}

export interface WorkflowSaved {
  id: number;
  version: number;
}

export interface ApprovalHistoryEntry {
  id: number;
  changeSetId: string;
  transactionType: TransactionType;
  transactionTypeLabel: string;
  workflowId: number | null;
  field: string;
  previousValue: string | null;
  newValue: string | null;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

export interface EmployeeOption {
  id: number;
  empCode: string | null;
  name: string;
}

export interface ApprovalPreview {
  transactionType: TransactionType;
  transactionTypeLabel: string;
  employeeId: number;
  employeeName: string;
  position: string | null;
  department: string | null;
  division: string | null;
  method: ApprovalMethod | null;
  organogramLevels: number | null;
  workflow: WorkflowReference | null;
  matchedBy: string | null;
  levels: LevelView[];
  message: string;
}

/** A position as the level pickers offer it (from /api/leave/setup/positions). */
export interface SetupPosition {
  positionId: number;
  code: string | null;
  description: string;
  isActive: boolean;
  holderName: string | null;
  holderIsActing: boolean;
  isVacant: boolean;
}
