import {
  ActionsView,
  DashboardView,
  InboxView,
  RoundView,
  TimelineEvent,
  TransactionDetail,
  TransactionListItem,
  WorkspaceCapabilities,
} from './workspace.models';

export function capabilities(overrides: Partial<WorkspaceCapabilities> = {}): WorkspaceCapabilities {
  return {
    isEmployee: true,
    canRequestLeave: true,
    canCaptureLeave: false,
    canAdjust: false,
    canViewCalendar: false,
    isLeaveSetup: false,
    isMasterApprover: false,
    holdsApprovalPosition: false,
    hasTeam: false,
    ...overrides,
  };
}

export function listItem(overrides: Partial<TransactionListItem> = {}): TransactionListItem {
  return {
    transactionType: 'SelfService',
    id: 47,
    documentNumber: 'LR-47',
    employee: { employeeId: 1, empCode: 'E001', name: 'Rita Requester' },
    department: 'Finance',
    division: 'Budget',
    leaveType: 'Annual Leave',
    leaveTypeColor: '#16a34a',
    startDate: '2027-04-05',
    endDate: '2027-04-06',
    effectiveDate: null,
    units: 2,
    unit: 'Days',
    status: 'Submitted',
    createdDate: '2026-10-28T08:00:00Z',
    submittedDate: '2026-10-28T08:05:00Z',
    progress: {
      stage: 'Awaiting Level 1 recommendation',
      tone: 'Pending',
      runStatus: 'Pending',
      outcome: null,
      currentLevelNo: 1,
      levelCount: 2,
      currentLevelLabel: 'Level 1 recommendation',
      currentPositions: [
        { positionId: 510, description: 'Supervisor (510)', holderName: 'Andile Approver', holderIsActing: false, isVacant: false, isDisabled: false },
      ],
    },
    relation: null,
    instanceId: 9,
    instanceVersion: 3,
    ...overrides,
  };
}

export function dashboard(overrides: Partial<DashboardView> = {}): DashboardView {
  return {
    me: { employeeId: 1, empCode: 'E001', name: 'Rita Requester' },
    myPosition: 'Clerk (500)',
    processingEnabled: false,
    capabilities: capabilities(),
    balances: [{ leaveTypeId: 18, leaveType: 'Annual Leave', unit: 'Days', balance: 15, pending: 2, available: 13 }],
    myOpen: [listItem()],
    myRecent: [],
    awaitingMyActionCount: 0,
    awaitingMyAction: [],
    teamSize: 0,
    teamPendingCount: 0,
    teamUpcoming: [],
    exceptionCount: null,
    ...overrides,
  };
}

export function inbox(overrides: Partial<InboxView> = {}): InboxView {
  return {
    processingEnabled: false,
    capabilities: capabilities({ holdsApprovalPosition: true }),
    items: [
      listItem({ relation: 'Action', employee: { employeeId: 2, empCode: 'E002', name: 'Thabo Team' } }),
      listItem({
        id: 129,
        documentNumber: 'LA-129',
        transactionType: 'Adjustment',
        relation: 'ViewOnly',
        startDate: null,
        endDate: null,
        effectiveDate: '2027-01-15',
        employee: { employeeId: 3, empCode: 'E003', name: 'Vusi Viewed' },
      }),
    ],
    exceptions: null,
    ...overrides,
  };
}

export function event(overrides: Partial<TimelineEvent> = {}): TimelineEvent {
  return {
    id: 1,
    eventType: 'Submitted',
    tone: 'Info',
    title: 'Submitted',
    levelNo: null,
    actor: { employeeId: 1, empCode: 'E001', name: 'Rita Requester' },
    actorUserName: 'Rita Requester',
    position: null,
    isActing: false,
    isMasterApprover: false,
    detail: null,
    comment: null,
    occurredAt: '2026-10-28T08:05:00Z',
    ...overrides,
  };
}

export function round(overrides: Partial<RoundView> = {}): RoundView {
  return {
    instanceId: 9,
    version: 3,
    roundNo: 1,
    method: 'Organogram',
    organogramLevels: 2,
    workflowName: null,
    workflowMatch: null,
    status: 'Pending',
    outcome: null,
    currentLevelNo: 1,
    submittedDate: '2026-10-28T08:05:00Z',
    submittedBy: 'Rita Requester',
    completedDate: null,
    steps: [
      {
        levelNo: 1,
        label: 'Level 1 recommendation',
        role: 'LeaveRecommender',
        status: 'Pending',
        tone: 'Pending',
        exceptionCode: null,
        exceptionMessage: null,
        positions: [
          { positionId: 510, description: 'Supervisor (510)', holderName: 'Andile Approver', holderIsActing: true, isVacant: false, isDisabled: false, holderEmployeeId: 349 },
        ],
        actionedBy: null,
        actionedVia: null,
        actionedAsActing: false,
        closedDate: null,
        comment: null,
      },
    ],
    timeline: [event()],
    ...overrides,
  };
}

export function actions(overrides: Partial<ActionsView> = {}): ActionsView {
  return {
    processingEnabled: false,
    instanceId: 9,
    version: 3,
    canApprove: false,
    canDecline: false,
    canOverride: false,
    canCancel: false,
    actingThrough: null,
    notice: 'Approval processing is not switched on yet: it waits for the ledger posting integration. Nothing was changed.',
    ...overrides,
  };
}

export function detail(overrides: Partial<TransactionDetail> = {}): TransactionDetail {
  return {
    summary: listItem(),
    access: { level: 'Full', own: false, approver: true, approvalChain: false, hr: false, masterApprover: false, manager: false, setup: false },
    request: {
      source: 'SelfService',
      leaveBaseType: 'WorkingDays',
      startDate: '2027-04-05',
      endDate: '2027-04-06',
      firstDayIsHalfDay: false,
      lastDayIsHalfDay: false,
      totalUnits: 2,
      unit: 'Days',
      reason: 'Medical appointment',
      notes: 'Private note',
      manualDocumentNumber: null,
      decisionReason: null,
      cancellationReason: null,
      days: [],
    },
    adjustment: null,
    balances: [{ leaveTypeId: 18, leaveType: 'Annual Leave', unit: 'Days', balance: 15, pending: 2, available: 13 }],
    documents: [
      { id: 5, fileName: 'certificate.pdf', description: 'Medical certificate', contentType: 'application/pdf', sizeBytes: 100, uploadedBy: 'Rita Requester', uploadedDate: '2026-10-28T08:00:00Z' },
    ],
    rounds: [round()],
    actions: actions({ canApprove: true, canDecline: true, actingThrough: 'Supervisor (510)' }),
    ...overrides,
  };
}
