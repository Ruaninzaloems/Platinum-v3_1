/** Reports › Leave Reports (API /api/leave/reports/{report}, permission 3316). */

export type LeaveReportKey =
  | 'captured-transactions'
  | 'transaction-status'
  | 'leave-taken'
  | 'leave-taken-on-monday'
  | 'leave-balance';

/** How each report page asks for its dates and filters (from the route's data). */
export interface LeaveReportDefinition {
  key: LeaveReportKey;
  title: string;
  subtitle: string;
  /** range: From and To; asAt: one date. */
  dates: 'range' | 'asAt';
  fromLabel?: string;
  toLabel?: string;
  /** Show the Status filter (transaction reports). */
  statusFilter: boolean;
}

export const LEAVE_REPORTS: Record<LeaveReportKey, LeaveReportDefinition> = {
  'captured-transactions': {
    key: 'captured-transactions',
    title: 'Captured Leave Transactions',
    subtitle: 'Leave requests and adjustments captured in a date range, with their approval status and first approver',
    dates: 'range',
    fromLabel: 'Captured From',
    toLabel: 'Captured To',
    statusFilter: true,
  },
  'transaction-status': {
    key: 'transaction-status',
    title: 'Leave Transaction Status',
    subtitle: 'Leave requests and adjustments dated in a range, with their status and approvers at each level',
    dates: 'range',
    fromLabel: 'From Date',
    toLabel: 'To Date',
    statusFilter: true,
  },
  'leave-taken': {
    key: 'leave-taken',
    title: 'Leave Taken',
    subtitle: 'Approved leave taken in a date range, per employee',
    dates: 'range',
    fromLabel: 'From Date',
    toLabel: 'To Date',
    statusFilter: false,
  },
  'leave-taken-on-monday': {
    key: 'leave-taken-on-monday',
    title: 'Leave Taken on a Monday',
    subtitle: 'Approved leave that falls on a Monday, one row per Monday',
    dates: 'range',
    fromLabel: 'From Date',
    toLabel: 'To Date',
    statusFilter: false,
  },
  'leave-balance': {
    key: 'leave-balance',
    title: 'Leave Balance',
    subtitle: 'Leave balances per employee and Leave Type as at a date',
    dates: 'asAt',
    toLabel: 'As at Date',
    statusFilter: false,
  },
};

export interface LeaveReportQuery {
  from: string | null;
  to: string;
  search: string;
  departmentId: number | null;
  divisionId: number | null;
  cycleId: number | null;
  leaveSchemeId: number | null;
  leaveTypeId: number | null;
  status: string | null;
}

export interface ReportColumn {
  key: string;
  label: string;
  type: 'text' | 'number' | 'date';
  width: number;
}

export interface ReportTotal {
  leaveType: string;
  unit: string;
  rows: number;
  employees: number;
  units: number;
}

export interface ReportCriterion {
  label: string;
  value: string;
}

export type ReportCell = string | number | null;

export interface LeaveReport {
  key: LeaveReportKey;
  title: string;
  organisationName: string | null;
  generatedAt: string;
  criteria: ReportCriterion[];
  notes: string[];
  columns: ReportColumn[];
  rows: Record<string, ReportCell>[];
  totalsLabel: string | null;
  totals: ReportTotal[];
}
