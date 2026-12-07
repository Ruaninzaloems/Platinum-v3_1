/** Shared test data for the Leave Scheme specs (not part of the app bundle). */
import {
  ConditionOfService,
  LeaveScheme,
  LeaveTypeOption,
  SchemeLink,
} from './leave-schemes.models';

export const CONDITIONS: ConditionOfService[] = [
  {
    id: 1,
    code: 'SALGBC',
    description: 'Bargaining Council Agreement',
    name: 'SALGBC – Bargaining Council Agreement',
    enabled: true,
    startDate: '2017-07-01',
    endDate: null,
  },
  {
    id: 2,
    code: 'SnrManager',
    description: 'Senior Managers',
    name: 'SnrManager – Senior Managers',
    enabled: true,
    startDate: '2017-07-01',
    endDate: null,
  },
  {
    id: 9,
    code: 'Old',
    description: 'Retired Conditions',
    name: 'Old – Retired Conditions',
    enabled: false,
    startDate: '2000-01-01',
    endDate: '2016-12-31',
  },
];

export const OPTIONS: LeaveTypeOption[] = [
  {
    id: 18,
    description: 'Annual Leave',
    leaveBaseType: 'WorkingDays',
    balanceUnit: 'Days',
    startDate: '2026-07-01',
    endDate: null,
    isActive: true,
    accrualSummary: 'P1: 1.3333 days monthly',
    forfeitSummary: 'P1: carry forward max 5 days, forfeits unused',
  },
  {
    id: 19,
    description: 'Sick Leave',
    leaveBaseType: 'WorkingDays',
    balanceUnit: 'Days',
    startDate: '2027-01-01',
    endDate: '2029-12-31',
    isActive: false,
    accrualSummary: 'P1: 36 days once-off',
    forfeitSummary: 'P1: no carry forward, forfeits unused',
  },
];

export function link(overrides: Partial<SchemeLink> = {}): SchemeLink {
  return {
    id: 31,
    leaveTypeId: 18,
    startDate: '2026-07-01',
    endDate: null,
    status: 'Active',
    hasTakenEffect: true,
    removalEndDate: '2026-10-14',
    ...overrides,
  };
}

export function scheme(overrides: Partial<LeaveScheme> = {}): LeaveScheme {
  return {
    id: 4,
    version: 639000000000000000,
    description: 'Municipal Staff',
    conditionOfServiceId: 1,
    startDate: '2026-07-01',
    endDate: null,
    status: 'Active',
    links: [link()],
    today: '2026-10-15',
    usageChecksAvailable: false,
    createdBy: 17,
    createdByName: 'Thandi Mokoena',
    createdDate: '2026-10-15T08:00:00Z',
    modifiedBy: null,
    modifiedByName: null,
    modifiedDate: null,
    ...overrides,
  };
}
