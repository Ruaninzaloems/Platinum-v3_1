import { LeaveReason, LeaveReasonListItem, LeaveReasonTypeOption } from './leave-reasons.models';

export const TYPES: LeaveReasonTypeOption[] = [
  { id: 18, description: 'Annual Leave', startDate: '2026-03-01', endDate: null, ended: false },
  { id: 69, description: 'Sick Leave', startDate: '2026-03-01', endDate: null, ended: false },
  {
    id: 5,
    description: 'Old Study Leave',
    startDate: '2020-01-01',
    endDate: '2025-12-31',
    ended: true,
  },
];

export function listItem(overrides: Partial<LeaveReasonListItem> = {}): LeaveReasonListItem {
  return {
    id: 1,
    version: 638950000000000000,
    leaveTypeId: 18,
    leaveType: 'Annual Leave',
    leaveTypeEnded: false,
    description: 'Family holiday',
    enabled: true,
    lastChanged: '2026-10-19T09:30:15Z',
    lastChangedBy: 42,
    lastChangedByName: 'Test User',
    ...overrides,
  };
}

export const ITEMS: LeaveReasonListItem[] = [
  listItem(),
  listItem({ id: 2, leaveTypeId: 69, leaveType: 'Sick Leave', description: 'Doctor visit' }),
  listItem({
    id: 3,
    leaveTypeId: 69,
    leaveType: 'Sick Leave',
    description: 'Hospital',
    enabled: false,
  }),
  listItem({
    id: 4,
    leaveTypeId: 5,
    leaveType: 'Old Study Leave',
    leaveTypeEnded: true,
    description: 'Exam',
  }),
];

export function reason(overrides: Partial<LeaveReason> = {}): LeaveReason {
  return {
    id: 2,
    version: 638950000000000000,
    leaveTypeId: 69,
    leaveType: 'Sick Leave',
    leaveTypeEnded: false,
    description: 'Doctor visit',
    enabled: true,
    today: '2026-10-19',
    createdBy: 42,
    createdByName: 'Test User',
    createdDate: '2026-10-19T09:30:15Z',
    modifiedBy: null,
    modifiedByName: null,
    modifiedDate: null,
    ...overrides,
  };
}
