/** Reports › Leave Register (API /api/leave/reports/leave-register, permission 3314). */

export interface OrganisationUnit {
  id: number;
  name: string;
  code: string | null;
  departmentId: number | null;
  enabled: boolean;
}

export interface RegisterOption {
  id: number;
  name: string;
}

export interface LeaveRegisterFilters {
  departments: OrganisationUnit[];
  divisions: OrganisationUnit[];
  cycles: RegisterOption[];
  leaveSchemes: RegisterOption[];
  leaveTypes: RegisterOption[];
  organisationName: string | null;
}

export interface LeaveRegisterQuery {
  from: string;
  to: string;
  search: string;
  departmentId: number | null;
  divisionId: number | null;
  cycleId: number | null;
  leaveSchemeId: number | null;
  leaveTypeId: number | null;
}

export type RegisterLineKind = 'opening' | 'accrued' | 'taken' | 'adjustment' | 'carriedForward' | 'forfeited' | 'encashed';

export interface RegisterLine {
  kind: RegisterLineKind;
  description: string;
  startDate: string;
  endDate: string;
  documentNumber: string | null;
  details: string | null;
  captureDate: string | null;
  units: number;
  balance: number;
}

export interface RegisterTotals {
  broughtForward: number;
  openingLoaded: number;
  accrued: number;
  taken: number;
  adjusted: number;
  carriedForward: number;
  forfeited: number;
  encashed: number;
  closing: number;
}

export interface RegisterRule {
  ruleId: number;
  deductionPriority: number;
  description: string;
  lines: RegisterLine[];
  totals: RegisterTotals;
}

export interface RegisterLeaveType {
  leaveTypeId: number;
  description: string;
  unit: 'days' | 'hours';
  rules: RegisterRule[];
  totals: RegisterTotals;
}

export interface RegisterEmployeeFacts {
  id: number;
  empCode: string | null;
  name: string;
  joiningDate: string | null;
  endDate: string | null;
  department: string | null;
  division: string | null;
  cycle: string | null;
  leaveScheme: string | null;
}

export interface RegisterEmployee {
  employee: RegisterEmployeeFacts;
  leaveTypes: RegisterLeaveType[];
}

export interface RegisterTypeSummary {
  leaveTypeId: number;
  description: string;
  unit: 'days' | 'hours';
  employees: number;
  totals: RegisterTotals;
}

export interface RegisterCriterion {
  label: string;
  value: string;
}

export interface LeaveRegisterReport {
  from: string;
  to: string;
  organisationName: string | null;
  generatedAt: string;
  criteria: RegisterCriterion[];
  employeesInScope: number;
  employeesWithoutLeave: number;
  summary: RegisterTypeSummary[];
  employees: RegisterEmployee[];
}
