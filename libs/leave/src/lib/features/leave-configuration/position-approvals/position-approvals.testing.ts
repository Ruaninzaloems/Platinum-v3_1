import {
  PositionApprovalDetail,
  PositionApprovalOverview,
  PositionHolder,
  PositionListItem,
  ReportingLine,
} from './position-approvals.models';

export function holder(overrides: Partial<PositionHolder> = {}): PositionHolder {
  return {
    employeeId: 200,
    employeeName: 'Manny Manager',
    empCode: 'E200',
    isActing: false,
    isVacant: false,
    isAmbiguous: false,
    incumbentEmployeeId: 200,
    incumbentName: 'Manny Manager',
    ...overrides,
  };
}

export function listItem(overrides: Partial<PositionListItem> = {}): PositionListItem {
  return {
    id: 2,
    code: 'P2',
    description: 'Manager Electrical (2)',
    departmentId: 10,
    department: 'Technical Services',
    divisionId: 20,
    division: 'Electrical',
    isActive: true,
    holder: holder(),
    isLeaveRecommender: false,
    isLeaveApprover: false,
    superiorPositionId: 1,
    superior: 'Director Technical (1)',
    subordinateCount: 1,
    exceptionCount: 0,
    ...overrides,
  };
}

export function overview(overrides: Partial<PositionApprovalOverview> = {}): PositionApprovalOverview {
  return {
    today: '2026-10-26',
    canEditStructure: true,
    schemaProblems: [],
    departments: [
      { id: 10, name: 'Technical Services', departmentId: null, enabled: true },
      { id: 11, name: 'Finance', departmentId: null, enabled: true },
    ],
    divisions: [
      { id: 20, name: 'Electrical', departmentId: 10, enabled: true },
      { id: 21, name: 'Budget', departmentId: 11, enabled: true },
    ],
    positions: [
      listItem({ id: 1, description: 'Director Technical (1)', isLeaveApprover: true, superiorPositionId: null, superior: null }),
      listItem(),
      listItem({
        id: 3,
        description: 'Supervisor Electrical (3)',
        isLeaveRecommender: true,
        holder: holder({ employeeId: 500, employeeName: 'Andy Acting', isActing: true, incumbentEmployeeId: 300, incumbentName: 'Sue Supervisor' }),
        superiorPositionId: 2,
        superior: 'Manager Electrical (2)',
        exceptionCount: 1,
      }),
      listItem({
        id: 4,
        description: 'Budget Officer (4)',
        departmentId: 11,
        department: 'Finance',
        divisionId: 21,
        division: 'Budget',
        holder: holder({ employeeId: null, employeeName: null, isVacant: true, incumbentEmployeeId: null, incumbentName: null }),
      }),
    ],
    errorCount: 1,
    warningCount: 0,
    ...overrides,
  };
}

export function line(overrides: Partial<ReportingLine> = {}): ReportingLine {
  return {
    superiorPositionId: 1,
    superior: 'Director Technical (1)',
    subordinatePositionId: 2,
    subordinate: 'Manager Electrical (2)',
    startDate: '2025-01-01',
    endDate: null,
    status: 'Current',
    canEnd: true,
    canDelete: false,
    hasTimeOfDay: false,
    ...overrides,
  };
}

export function detail(overrides: Partial<PositionApprovalDetail> = {}): PositionApprovalDetail {
  return {
    today: '2026-10-26',
    canEditStructure: true,
    schemaProblems: [],
    position: listItem(),
    roles: {
      version: 3,
      isRecommender: true,
      isApprover: false,
      lastChangedBy: 42,
      lastChangedByName: 'Thandi Mokoena',
      lastChanged: '2026-10-20T08:00:00Z',
    },
    reportsTo: [line()],
    reportingHere: [
      line({ superiorPositionId: 2, superior: 'Manager Electrical (2)', subordinatePositionId: 3, subordinate: 'Supervisor Electrical (3)', startDate: '2026-10-26', canDelete: true }),
    ],
    acting: [],
    exceptions: [],
    roleHistory: [],
    changes: [],
    ...overrides,
  };
}
