import { HttpErrorResponse } from '@angular/common/http';

// JSON contracts of /api/leave/position-approvals. Dates are ISO yyyy-MM-dd; a null end date is open-ended.

/** Who holds the position's authority today: an active acting employee replaces the permanent incumbent. */
export interface PositionHolder {
  employeeId: number | null;
  employeeName: string | null;
  empCode: string | null;
  isActing: boolean;
  isVacant: boolean;
  /** Overlapping acting appointments (invalid data): nobody holds the authority. */
  isAmbiguous: boolean;
  incumbentEmployeeId: number | null;
  incumbentName: string | null;
}

export interface PositionListItem {
  id: number;
  code: string | null;
  description: string;
  departmentId: number;
  department: string | null;
  divisionId: number | null;
  division: string | null;
  isActive: boolean;
  holder: PositionHolder;
  isLeaveRecommender: boolean;
  isLeaveApprover: boolean;
  superiorPositionId: number | null;
  superior: string | null;
  subordinateCount: number;
  exceptionCount: number;
}

export interface OrganisationOption {
  id: number;
  name: string;
  departmentId: number | null;
  enabled: boolean;
}

export interface PositionApprovalOverview {
  today: string;
  /** False when the shared position tables differ from what Leave expects: reporting lines and acting are read-only. */
  canEditStructure: boolean;
  schemaProblems: string[];
  departments: OrganisationOption[];
  divisions: OrganisationOption[];
  positions: PositionListItem[];
  errorCount: number;
  warningCount: number;
}

export type IssueSeverity = 'Error' | 'Warning';

export interface PositionIssue {
  code: string;
  severity: IssueSeverity;
  positions: { id: number; description: string }[];
  message: string;
}

export interface PositionExceptions {
  today: string;
  canEditStructure: boolean;
  schemaProblems: string[];
  exceptions: PositionIssue[];
}

export interface PositionRoles {
  /** Null while the position has no role row. */
  version: number | null;
  isRecommender: boolean;
  isApprover: boolean;
  lastChangedBy: number | null;
  lastChangedByName: string | null;
  lastChanged: string | null;
}

export type PeriodStatus = 'Current' | 'Future' | 'Ended';

export interface ReportingLine {
  superiorPositionId: number;
  superior: string;
  subordinatePositionId: number;
  subordinate: string;
  startDate: string;
  endDate: string | null;
  status: PeriodStatus;
  canEnd: boolean;
  /** Starts today or later: may be deleted (e.g. a same-day correction). */
  canDelete: boolean;
  hasTimeOfDay: boolean;
}

export interface ActingAppointment {
  positionId: number;
  employeeId: number;
  employeeName: string;
  empCode: string | null;
  startDate: string;
  endDate: string | null;
  status: PeriodStatus;
  canEnd: boolean;
  canDelete: boolean;
  hasTimeOfDay: boolean;
}

export interface RoleHistoryEntry {
  id: number;
  previousIsRecommender: boolean | null;
  isRecommender: boolean;
  previousIsApprover: boolean | null;
  isApprover: boolean;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

export interface StructureChange {
  id: number;
  changeSetId: string;
  itemKind: 'Anchor' | 'ReportingLine' | 'ActingAppointment';
  changeType: 'Added' | 'EndDateChanged' | 'Deleted';
  description: string;
  startDate: string | null;
  previousEndDate: string | null;
  endDate: string | null;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

export interface PositionApprovalDetail {
  today: string;
  canEditStructure: boolean;
  schemaProblems: string[];
  position: PositionListItem;
  roles: PositionRoles;
  /** This position's own reporting lines (to its superiors), latest first. */
  reportsTo: ReportingLine[];
  /** Lines of the positions that report to this one. */
  reportingHere: ReportingLine[];
  acting: ActingAppointment[];
  exceptions: PositionIssue[];
  roleHistory: RoleHistoryEntry[];
  changes: StructureChange[];
}

export interface ActingEmployeeOption {
  id: number;
  empCode: string | null;
  name: string;
}

/** A position as the pickers show it. */
export interface PositionOption {
  id: number;
  description: string;
  detail: string | null;
}

/** The superior a position reports to on `date` per its lines, or null when none (or more than one). */
export function superiorOn(lines: ReportingLine[], date: string): number | null {
  const inForce = lines.filter((line) => line.startDate <= date && (line.endDate === null || line.endDate >= date));
  return inForce.length === 1 ? inForce[0].superiorPositionId : null;
}

/** The message of a refused change: validation messages, the conflict title, or a generic fallback. */
export function errorMessage(error: unknown, fallback: string): string {
  if (error instanceof HttpErrorResponse) {
    const body = error.error as { errors?: Record<string, string[]>; title?: string } | null;
    if (error.status === 400 && body?.errors) {
      return Object.values(body.errors).flat().join(' ');
    }
    if ((error.status === 409 || error.status === 404) && body?.title) {
      return body.title;
    }
    if (error.status === 403) {
      return 'You do not have permission to make this change.';
    }
  }
  return fallback;
}
