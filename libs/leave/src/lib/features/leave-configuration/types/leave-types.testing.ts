/** Shared test data and DOM helpers for the Leave Type specs (not part of the app bundle). */
import { LeaveType, LeaveTypeLookups, LeaveTypeRule } from './leave-types.models';


export const LOOKUPS: LeaveTypeLookups = {
  leaveClassifications: [
    { id: 1, name: 'Annual Leave', enabled: true, color: '#3CB371', abbreviation: 'A' },
    { id: 2, name: 'Sick Leave', enabled: true, color: 'red; background:url(x)', abbreviation: 'S' },
  ],
  genders: [
    { id: 1, name: 'Female', enabled: true },
    { id: 2, name: 'Male', enabled: true },
  ],
  salaryHeads: [
    { id: 1, name: 'Basic Salary', enabled: true },
    { id: 251, name: 'Wages', enabled: true },
    { id: 10, name: 'Overtime @ 1.5', enabled: false },
  ],
};

export function rule(overrides: Partial<LeaveTypeRule> = {}): LeaveTypeRule {
  return {
    id: 11,
    version: 638950000000000000,
    deductionPriority: 1,
    description: 'Non-accumulative',
    serviceFrom: 0,
    serviceTo: null,
    serviceUnit: 'Months',
    accrualInterval: 'Monthly',
    accrualAmount: 1.3333,
    accrualPerUnitsWorked: null,
    salaryHeadIds: [],
    maxAccumulation: 16,
    proRataAccrual: true,
    proRataOnTermination: false,
    allowCarryForward: true,
    maxCarryForward: 5,
    carryForwardExpiryDays: 180,
    carryForwardBalanceThreshold: null,
    forfeitUnusedLeave: true,
    paymentType: 'FullPay',
    commitment: true,
    startDate: '2026-07-01',
    endDate: null,
    ...overrides,
  };
}

export function leaveType(overrides: Partial<LeaveType> = {}): LeaveType {
  return {
    id: 5,
    version: 638950000000000001,
    description: 'Annual Leave (24)',
    leaveClassificationId: 1,
    leaveBaseType: 'WorkingDays',
    includePublicHolidays: false,
    balanceUnit: 'Days',
    applicableGenderId: null,
    cycleStartBasis: 'EmployeeStartDate',
    cycleStartDate: null,
    cycleLengthMonths: 12,
    maxAccumulation: 48,
    displayBalanceOnPayslip: true,
    documentRequired: false,
    documentRequiredAfterDays: null,
    documentRequiredAfterOccurrences: null,
    documentOccurrencePeriodWeeks: null,
    allowNegativeBalance: false,
    negativeBalanceLimit: null,
    allowEncashment: false,
    minEncashment: null,
    maxEncashment: null,
    encashOnTermination: false,
    startDate: '2026-07-01',
    endDate: null,
    rules: [rule()],
    nextDeductionPriority: 2,
    ruleDefaults: { paymentType: 'FullPay', commitment: true },
    balanceUnitLocked: false,
    today: '2026-10-13',
    createdBy: 17,
    createdByName: 'Thandi Mokoena',
    createdDate: '2026-10-13T08:00:00Z',
    modifiedBy: null,
    modifiedByName: null,
    modifiedDate: null,
    ...overrides,
  };
}

/** Clicks the Material radio button whose label contains `label` (inside `root`). */
export function chooseRadio(root: ParentNode, label: string): void {
  const button = Array.from(root.querySelectorAll('mat-radio-button')).find((element) =>
    element.textContent?.includes(label),
  );
  if (!button) {
    throw new Error(`No radio button labelled "${label}"`);
  }
  button.querySelector<HTMLInputElement>('input')!.click();
}

/** Types into an input (by id) and blurs it, as a user would. */
export function typeInto(root: ParentNode, id: string, value: string): void {
  const input = root.querySelector<HTMLInputElement>(`#${id}`);
  if (!input) {
    throw new Error(`No input #${id}`);
  }
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('blur'));
}

export function selectOption(root: ParentNode, id: string, text: string): void {
  const select = root.querySelector<HTMLSelectElement>(`#${id}`)!;
  const index = Array.from(select.options).findIndex((option) => option.text.includes(text));
  select.selectedIndex = index;
  select.dispatchEvent(new Event('change'));
}

export function buttonWithText(root: ParentNode, text: string): HTMLButtonElement {
  const button = Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find((element) =>
    element.textContent?.includes(text),
  );
  if (!button) {
    throw new Error(`No button "${text}"`);
  }
  return button;
}
