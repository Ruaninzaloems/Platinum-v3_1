import { ApprovalOverview, SetupPosition, TransactionTypeView, WorkflowDetail, WorkflowListItem } from './approval-workflows.models';

export function typeView(overrides: Partial<TransactionTypeView> = {}): TransactionTypeView {
  return {
    transactionType: 'CaptureLeave',
    label: 'Capture Leave',
    setup: null,
    activeDefault: null,
    workflowCount: 0,
    activeCount: 0,
    ...overrides,
  };
}

export function workflowItem(overrides: Partial<WorkflowListItem> = {}): WorkflowListItem {
  return {
    id: 7,
    version: 2,
    transactionType: 'CaptureLeave',
    transactionTypeLabel: 'Capture Leave',
    name: 'Default Leave Request Workflow',
    departmentId: null,
    divisionId: null,
    scope: 'Default',
    isActive: true,
    levelCount: 2,
    positionCount: 3,
    lastChanged: '2026-10-27T08:00:00Z',
    ...overrides,
  };
}

export function approvalOverview(overrides: Partial<ApprovalOverview> = {}): ApprovalOverview {
  return {
    transactionTypes: [
      typeView({
        setup: { method: 'Configured', organogramLevels: null, version: 1, lastChanged: '2026-10-27T08:00:00Z' },
        activeDefault: { id: 7, name: 'Default Leave Request Workflow' },
        workflowCount: 2,
        activeCount: 1,
      }),
      typeView({ transactionType: 'SelfService', label: 'Self-Service' }),
      typeView({ transactionType: 'Adjustment', label: 'Adjustment' }),
      typeView({ transactionType: 'Encashment', label: 'Encashment' }),
      typeView({ transactionType: 'OpeningBalance', label: 'Opening Balance' }),
    ],
    workflows: [
      workflowItem(),
      workflowItem({ id: 8, name: 'Finance Workflow', departmentId: 11, scope: 'Department: Finance', isActive: false }),
    ],
    departments: [
      { id: 10, name: 'Technical Services', departmentId: null, enabled: true },
      { id: 11, name: 'Finance', departmentId: null, enabled: true },
    ],
    divisions: [
      { id: 20, name: 'Electrical', departmentId: 10, enabled: true },
      { id: 21, name: 'Budget', departmentId: 11, enabled: true },
    ],
    ...overrides,
  };
}

export const SETUP_POSITIONS: SetupPosition[] = [
  { positionId: 100, code: 'P100', description: 'Payroll Manager (100)', isActive: true, holderName: 'Pat Payroll', holderIsActing: false, isVacant: false },
  { positionId: 101, code: 'P101', description: 'HR Manager (101)', isActive: true, holderName: null, holderIsActing: false, isVacant: true },
  { positionId: 102, code: 'P102', description: 'Chief Financial Officer (102)', isActive: true, holderName: 'Casey Finance', holderIsActing: true, isVacant: false },
];

export function workflowDetail(overrides: Partial<WorkflowDetail> = {}): WorkflowDetail {
  return {
    id: 7,
    version: 2,
    transactionType: 'CaptureLeave',
    transactionTypeLabel: 'Capture Leave',
    name: 'Default Leave Request Workflow',
    departmentId: null,
    divisionId: null,
    scope: 'Default',
    isActive: true,
    isDefaultInUse: true,
    canChangeTransactionType: false,
    levels: [
      {
        levelNo: 1,
        positions: [{ positionId: 101, description: 'HR Manager (101)', isActive: true, holderName: null, holderIsActing: false, isVacant: true }],
      },
      {
        levelNo: 2,
        positions: [
          { positionId: 100, description: 'Payroll Manager (100)', isActive: true, holderName: 'Pat Payroll', holderIsActing: false, isVacant: false },
        ],
      },
    ],
    createdBy: 17,
    createdByName: 'Thandi Mokoena',
    createdDate: '2026-10-27T08:00:00Z',
    modifiedBy: null,
    modifiedByName: null,
    modifiedDate: null,
    ...overrides,
  };
}
