import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { selectOption } from '../../leave-configuration/types/leave-types.testing';
import { EmployeeSchemesPage } from './employee-schemes';
import { EmployeeLeaveItem, EmployeeLeaveOverview } from './employee-schemes.models';

function employee(overrides: Partial<EmployeeLeaveItem> = {}): EmployeeLeaveItem {
  return {
    id: 7,
    employeeNumber: '00000007',
    empCode: '0033',
    fullName: 'Thandi Mokoena',
    employmentStatus: 'Active',
    joiningDate: '2015-03-01',
    endDate: null,
    gender: 'Female',
    employeeType: 'Municipal Staff',
    employeeSubtype: 'Municipal Employees (Permanent)',
    conditionOfServiceId: 1,
    conditionOfService: 'SALGBC – Bargaining Council',
    shift: 'Mon–Fri: Normal Working Hours; Sat–Sun: Day Off',
    shiftRotation: 'Normal Hours',
    rotationWeek: 'Week 1',
    communicationMethods: [],
    emailAddress: null,
    cellNumber: null,
    state: 'Assigned',
    evaluationDate: '2026-10-19',
    currentAssignment: {
      id: 10,
      assignmentType: 'Scheme',
      leaveSchemeId: 8,
      leaveScheme: 'Municipal Staff',
      startDate: '2026-10-01',
      endDate: null,
      reason: null,
    },
    nextAssignmentStart: null,
    paused: false,
    reasons: [],
    notes: [],
    extraLeaveTypes: [],
    ...overrides,
  };
}

function overview(overrides: Partial<EmployeeLeaveOverview> = {}): EmployeeLeaveOverview {
  return {
    mode: { isV2: false, keyName: 'LeaveProcessingVersion', storedValue: null },
    v2StartDate: '2026-10-01',
    today: '2026-10-19',
    schemes: [
      { id: 8, description: 'Municipal Staff' },
      { id: 9, description: 'Senior Managers' },
    ],
    employees: [
      employee(),
      employee({
        id: 8,
        employeeNumber: '00000008',
        empCode: null,
        fullName: 'Sipho Dlamini',
        conditionOfServiceId: 2,
        conditionOfService: 'SnrManager – Senior Managers',
        state: 'RequiresReview',
        paused: true,
        reasons: [
          {
            code: 'ConditionOfServiceMismatch',
            message:
              "Municipal Staff is for SALGBC, but the employee's current Condition of Service is SnrManager.",
          },
        ],
      }),
      employee({
        id: 9,
        employeeNumber: '00000009',
        fullName: 'Lerato Nkosi',
        state: 'NotConfigured',
        currentAssignment: null,
        extraLeaveTypes: [],
      }),
      employee({
        id: 10,
        employeeNumber: '00000010',
        fullName: 'Ended Long Ago',
        employmentStatus: 'Ended',
        endDate: '2026-06-30',
        state: 'NotConfigured',
        evaluationDate: null,
        currentAssignment: null,
        notes: [
          'Employment ended before the V2 leave start date (01/10/2026); no assignment is needed.',
        ],
      }),
    ],
    ...overrides,
  };
}

describe('EmployeeSchemesPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<EmployeeSchemesPage>;
  let page: HTMLElement;

  async function load(data = overview()): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [EmployeeSchemesPage],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(EmployeeSchemesPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/employee-schemes').flush(data);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  afterEach(() => http?.verify());

  const rows = () => Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));

  it('warns that V2 processing is inactive while the mode key is not V2', async () => {
    await load();

    expect(page.textContent).toContain('Leave V2 processing is inactive (legacy mode).');
    expect(page.textContent).toContain('"LeaveProcessingVersion" is not set');
  });

  it('shows no inactive banner in V2 mode', async () => {
    await load(
      overview({ mode: { isV2: true, keyName: 'LeaveProcessingVersion', storedValue: 'V2' } }),
    );

    expect(page.textContent).not.toContain('processing is inactive');
  });

  it('lists only the key facts per employee, with issues summarised', async () => {
    await load();

    expect(rows()).toHaveLength(3); // the employee who ended before the V2 start is hidden by default
    const first = rows()[0].textContent ?? '';
    expect(first).toContain('Thandi Mokoena');
    expect(first).toContain('00000007');
    expect(first).toContain('SALGBC');
    expect(first).toContain('Assigned');
    expect(first).toContain('Municipal Staff');
    expect(first).not.toContain('01/10/2026');
    expect(first).not.toContain('Municipal Employees (Permanent)'); // details are on the employee page
    expect(first).not.toContain('Normal Working Hours');

    const review = rows()[1];
    expect(review.textContent).toContain('Requires review');
    expect(review.textContent).toContain('Paused');
    const issues = review.querySelector<HTMLElement>('.issue-count')!;
    expect(issues.textContent?.trim()).toBe('1 issue');
    expect(issues.title).toContain('current Condition of Service is SnrManager');
  });

  it('filters by state, paused, condition of service, scheme and search', async () => {
    await load();

    selectOption(page, 'stateFilter', 'Requires review');
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);

    selectOption(page, 'stateFilter', 'All states');
    selectOption(page, 'conditionFilter', 'SALGBC');
    fixture.detectChanges();
    expect(rows()).toHaveLength(2);

    selectOption(page, 'schemeFilter', 'Municipal Staff');
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);

    selectOption(page, 'conditionFilter', 'All conditions');
    selectOption(page, 'schemeFilter', 'All schemes');
    const search = page.querySelector<HTMLInputElement>('#employeeSchemeSearch')!;
    search.value = '00000009';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Not configured');
  });

  it('can include employees who ended before the V2 start, with the explanation', async () => {
    await load();

    page.querySelector<HTMLInputElement>('#includeEnded')!.click();
    fixture.detectChanges();

    expect(rows()).toHaveLength(4);
    expect(rows()[3].textContent).toContain('Ended');
    expect(
      rows()[3].querySelector<HTMLElement>('[title*="no assignment is needed"]'),
    ).not.toBeNull();
  });

  it('checks employee assignments on demand and shows the summary', async () => {
    await load();

    page.querySelector<HTMLButtonElement>('.toolbar .btn-primary')!.click();
    const request = http.expectOne('/api/leave/employee-schemes/check');
    expect(request.request.method).toBe('POST');
    request.flush({
      checkedAt: '2026-10-19T09:00:00Z',
      summary: {
        employees: 4,
        notConfigured: 1,
        notEntitled: 0,
        assigned: 1,
        requiresReview: 1,
        paused: 1,
        endedBeforeV2Start: 1,
        employmentDataErrors: 0,
      },
      overview: overview(),
    });
    await fixture.whenStable();
    fixture.detectChanges();

    const summary = page.querySelector('.check-summary')!.textContent ?? '';
    expect(summary).toContain('4 employees');
    expect(summary).toContain('1 require review');
    expect(summary).toContain('does not record or detect changes made in between');
  });

  it('pages long lists', async () => {
    const many = Array.from({ length: 120 }, (_, i) =>
      employee({
        id: 100 + i,
        employeeNumber: String(100 + i).padStart(8, '0'),
        fullName: `Employee ${i}`,
      }),
    );
    await load(overview({ employees: many }));

    expect(rows()).toHaveLength(50);
    expect(page.textContent).toContain('Page 1 of 3');
  });
});
