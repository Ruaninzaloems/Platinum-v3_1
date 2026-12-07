/** Contracts of /api/leave/types. Enums travel as names; dates as ISO `yyyy-MM-dd`; a null endDate is open-ended. */

export type LeaveBaseType = 'WorkingDays' | 'CalendarDays';
export type BalanceUnit = 'Days' | 'Hours';
export type CycleStartBasis = 'FixedDate' | 'EmployeeStartDate' | 'CalendarYear';
export type ServiceUnit = 'Months' | 'Years';
export type AccrualInterval = 'OnceOff' | 'Yearly' | 'Monthly' | 'DaysWorked' | 'HoursWorked';
export type PaymentType = 'FullPay' | 'HalfPay' | 'NoPay';
export type ChangeType = 'Created' | 'Updated' | 'Deleted' | 'Migrated';

export interface Option<T> {
  value: T;
  label: string;
}

export const LEAVE_BASE_TYPES: Option<LeaveBaseType>[] = [
  { value: 'WorkingDays', label: 'Working Days' },
  { value: 'CalendarDays', label: 'Calendar Days' },
];

export const BALANCE_UNITS: Option<BalanceUnit>[] = [
  { value: 'Days', label: 'Days' },
  { value: 'Hours', label: 'Hours' },
];

export const CYCLE_START_BASES: Option<CycleStartBasis>[] = [
  { value: 'FixedDate', label: 'Fixed Date' },
  { value: 'EmployeeStartDate', label: 'Employee Start Date' },
  { value: 'CalendarYear', label: 'Calendar Year' },
];

export const SERVICE_UNITS: Option<ServiceUnit>[] = [
  { value: 'Months', label: 'Months' },
  { value: 'Years', label: 'Years' },
];

export const ACCRUAL_INTERVALS: Option<AccrualInterval>[] = [
  { value: 'OnceOff', label: 'Once-off' },
  { value: 'Yearly', label: 'Yearly' },
  { value: 'Monthly', label: 'Monthly' },
  { value: 'DaysWorked', label: 'Days Worked' },
  { value: 'HoursWorked', label: 'Hours Worked' },
];

/** V3 "Leave Entitlement"; the codes behind these names match legacy EMS LeavePayout (1/2/3). */
export const PAYMENT_TYPES: Option<PaymentType>[] = [
  { value: 'FullPay', label: 'Full Pay' },
  { value: 'HalfPay', label: 'Half Pay' },
  { value: 'NoPay', label: 'No Pay' },
];

/** Const_LeaveClassification_sys "Annual Leave" (the ID EMS code relies on). */
export const ANNUAL_LEAVE_CLASSIFICATION_ID = 1;

export function labelOf<T>(options: Option<T>[], value: T | null | undefined): string {
  return options.find((option) => option.value === value)?.label ?? '';
}

/** "days" / "hours": the unit of every balance amount of a Leave Type. */
export function unitWord(unit: BalanceUnit | null | undefined): string {
  return unit === 'Hours' ? 'hours' : 'days';
}

export function isWorkedInterval(interval: AccrualInterval | null | undefined): boolean {
  return interval === 'DaysWorked' || interval === 'HoursWorked';
}

/** Unit of the "per X worked" divisor, which follows the interval rather than the balance unit. */
export function workedUnitWord(interval: AccrualInterval | null | undefined): string {
  return interval === 'HoursWorked' ? 'hours' : 'days';
}

export interface LookupItem {
  id: number;
  name: string;
  enabled: boolean;
  /** Leave Classifications only: calendar colour as stored in EMS, e.g. "#3CB371". */
  color?: string | null;
  /** Leave Classifications only: calendar abbreviation, e.g. "A". */
  abbreviation?: string | null;
}

export interface LeaveTypeLookups {
  leaveClassifications: LookupItem[];
  genders: LookupItem[];
  /** EMS earnings salary heads, for "Salary heads counted as worked" (Days and Hours Worked rules). */
  salaryHeads: LookupItem[];
}

export interface LeaveTypeListItem {
  id: number;
  description: string;
  leaveClassificationId: number;
  leaveClassification: string | null;
  leaveBaseType: LeaveBaseType;
  balanceUnit: BalanceUnit;
  startDate: string;
  endDate: string | null;
  ruleCount: number;
  isActive: boolean;
}

/** Editable Leave Type header values. */
export interface LeaveTypeValues {
  description: string;
  leaveClassificationId: number | null;
  leaveBaseType: LeaveBaseType | null;
  includePublicHolidays: boolean;
  balanceUnit: BalanceUnit | null;
  applicableGenderId: number | null;
  cycleStartBasis: CycleStartBasis | null;
  cycleStartDate: string | null;
  cycleLengthMonths: number | null;
  maxAccumulation: number | null;
  displayBalanceOnPayslip: boolean;
  documentRequired: boolean;
  documentRequiredAfterDays: number | null;
  documentRequiredAfterOccurrences: number | null;
  documentOccurrencePeriodWeeks: number | null;
  allowNegativeBalance: boolean;
  negativeBalanceLimit: number | null;
  allowEncashment: boolean;
  minEncashment: number | null;
  maxEncashment: number | null;
  encashOnTermination: boolean;
  startDate: string | null;
  endDate: string | null;
}

/** Editable deduction-priority rule values (the priority is assigned by the server). */
export interface LeaveTypeRuleValues {
  description: string;
  serviceFrom: number | null;
  serviceTo: number | null;
  serviceUnit: ServiceUnit | null;
  accrualInterval: AccrualInterval | null;
  accrualAmount: number | null;
  accrualPerUnitsWorked: number | null;
  /** Days and Hours Worked rules: the salary heads counted as worked; empty otherwise. */
  salaryHeadIds: number[];
  maxAccumulation: number | null;
  proRataAccrual: boolean;
  proRataOnTermination: boolean;
  allowCarryForward: boolean | null;
  maxCarryForward: number | null;
  carryForwardExpiryDays: number | null;
  carryForwardBalanceThreshold: number | null;
  forfeitUnusedLeave: boolean | null;
  paymentType: PaymentType | null;
  commitment: boolean;
  startDate: string | null;
  endDate: string | null;
}

export interface LeaveTypeRule extends LeaveTypeRuleValues {
  id: number;
  /** Optimistic-concurrency token; send it back with updates and deletes. */
  version: number;
  deductionPriority: number;
  serviceUnit: ServiceUnit;
  accrualInterval: AccrualInterval;
  accrualAmount: number;
  allowCarryForward: boolean;
  forfeitUnusedLeave: boolean;
  paymentType: PaymentType;
  startDate: string;
}

export interface LeaveTypeRuleDefaults {
  paymentType: PaymentType | null;
  commitment: boolean;
}

export interface LeaveType extends LeaveTypeValues {
  id: number;
  /** Optimistic-concurrency token; send it back with updates. */
  version: number;
  leaveClassificationId: number;
  leaveBaseType: LeaveBaseType;
  balanceUnit: BalanceUnit;
  cycleStartBasis: CycleStartBasis;
  cycleLengthMonths: number;
  startDate: string;
  rules: LeaveTypeRule[];
  nextDeductionPriority: number;
  ruleDefaults: LeaveTypeRuleDefaults;
  /** True once balances or transactions exist; the balance unit can then no longer change. */
  balanceUnitLocked: boolean;
  /** The effective date the server records for changes made now. */
  today: string;
  createdBy: number;
  createdByName: string | null;
  createdDate: string;
  modifiedBy: number | null;
  modifiedByName: string | null;
  modifiedDate: string | null;
}

export interface HistoryFieldChange {
  field: string;
  previousValue: string | null;
  newValue: string | null;
}

export interface HistoryEntry {
  id: number;
  changeType: ChangeType;
  effectiveDate: string;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
  ruleId: number | null;
  deductionPriority: number | null;
  ruleDescription: string | null;
  changes: HistoryFieldChange[];
}

export type ExportFormat = 'xlsx' | 'pdf';
