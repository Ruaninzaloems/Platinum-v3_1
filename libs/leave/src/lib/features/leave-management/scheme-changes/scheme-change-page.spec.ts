import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, MATERIAL_ANIMATIONS, provideNativeDateAdapter } from '@angular/material/core';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';

import { DayFirstDateAdapter } from '../../../core/dates';
import { SchemeChangePage } from './scheme-change-page';
import { SchemeChange, SchemeChangeImpact, SchemeChangeStart } from './scheme-changes.models';

const BASE = '/api/leave/scheme-changes';

function impact(overrides: Partial<SchemeChangeImpact> = {}): SchemeChangeImpact {
  return {
    employeeId: 7,
    fromAssignmentId: 11,
    fromAssignmentType: 'Scheme',
    fromLeaveSchemeId: 1,
    fromScheme: 'Permanent Employees 24',
    fromStartDate: '2026-07-01',
    types: [],
    blockingTransactions: [],
    errors: [],
    estimated: true,
    ...overrides,
  };
}

const PREVIEW = impact({
  types: [
    {
      leaveTypeId: 1,
      leaveType: 'Annual Leave 24',
      balanceUnit: 'Days',
      group: 'Ending',
      action: 'Transfer',
      targetLeaveTypeId: 2,
      targetLeaveType: 'Annual Leave 27',
      cycleStartDate: null,
      usesCycleStartDate: true,
      balances: [{ leaveTypeRuleId: 1, rule: 'Annual 24', balance: 12.5, outcome: 'Transferred', posted: false }],
      transferTargets: [2],
    },
    {
      leaveTypeId: 2,
      leaveType: 'Annual Leave 27',
      balanceUnit: 'Days',
      group: 'New',
      action: null,
      targetLeaveTypeId: null,
      targetLeaveType: null,
      cycleStartDate: null,
      usesCycleStartDate: true,
      balances: [],
      transferTargets: [],
    },
    {
      leaveTypeId: 3,
      leaveType: 'Sick Leave',
      balanceUnit: 'Days',
      group: 'Continuing',
      action: null,
      targetLeaveTypeId: null,
      targetLeaveType: null,
      cycleStartDate: null,
      usesCycleStartDate: true,
      balances: [],
      transferTargets: [],
    },
  ],
});

function start(overrides: Partial<SchemeChangeStart> = {}): SchemeChangeStart {
  return {
    employeeId: 7,
    empCode: 'E007',
    employeeName: 'Kasibe, Tanduxolo',
    conditionOfService: 'SALGBC – Bargaining Council',
    joiningDate: '2015-03-01',
    endDate: null,
    impact: impact(),
    schemes: [
      { id: 1, description: 'Permanent Employees 24', startDate: '2026-07-01', endDate: null, matchesConditionOfService: true },
      { id: 2, description: 'Permanent Employees 27', startDate: '2026-07-01', endDate: null, matchesConditionOfService: true },
      { id: 3, description: 'Councillors', startDate: '2026-07-01', endDate: null, matchesConditionOfService: false },
    ],
    openSchemeChangeId: null,
    ...overrides,
  };
}

function saved(overrides: Partial<SchemeChange> = {}): SchemeChange {
  return {
    id: 5,
    documentNumber: 'SC-5',
    version: 100,
    employeeId: 7,
    empCode: 'E007',
    employeeName: 'Kasibe, Tanduxolo',
    fromAssignmentId: 11,
    toAssignmentType: 'Scheme',
    toLeaveSchemeId: 2,
    toScheme: 'Permanent Employees 27',
    effectiveDate: '2027-01-01',
    reason: 'Promoted',
    status: 'Draft',
    newAssignmentId: null,
    submittedDate: null,
    decisionDate: null,
    decisionReason: null,
    cancelledDate: null,
    cancellationReason: null,
    createdBy: 42,
    createdByName: 'HR User',
    createdDate: '2026-11-24T08:00:00Z',
    decisions: [],
    impact: PREVIEW,
    mayEdit: true,
    maySubmit: true,
    mayCancel: true,
    ...overrides,
  };
}

describe('SchemeChangePage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<SchemeChangePage>;
  let page: HTMLElement;

  async function open(params: Record<string, string>): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [SchemeChangePage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(params) } } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(SchemeChangePage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function settle(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  afterEach(() => http.verify());

  it('starts from the current assignment and lists only schemes for the Condition of Service', async () => {
    await open({ employeeId: '7' });
    http.expectOne(`${BASE}/employees/7/start`).flush(start());
    await settle();

    expect(page.querySelector('.from-to')?.textContent).toContain('Permanent Employees 24');
    const options = [...page.querySelectorAll<HTMLOptionElement>('#toLeaveSchemeId option')].map((o) => o.textContent?.trim());
    expect(options).toEqual(['Select…', 'Permanent Employees 27']);
  });

  it('shows the impact, with the balance to transfer and the Leave Types that carry on', async () => {
    await open({ employeeId: '7' });
    http.expectOne(`${BASE}/employees/7/start`).flush(start({ impact: PREVIEW }));
    await settle();

    const rows = [...page.querySelectorAll('tbody tr')].map((r) => r.textContent ?? '');
    expect(rows[0]).toContain('Annual Leave 24');
    expect(rows[0]).toContain('12.5 days');
    expect(rows[1]).toContain('Annual Leave 27');
    expect(rows[2]).toContain('Carries on');
    expect((page.querySelector('.decision select') as HTMLSelectElement).value).toBe('Transfer');
  });

  it('points to the open change instead of starting a second one', async () => {
    await open({ employeeId: '7' });
    http.expectOne(`${BASE}/employees/7/start`).flush(start({ openSchemeChangeId: 5 }));
    await settle();

    expect(page.querySelector('.notice')?.textContent).toContain('SC-5');
    expect([...page.querySelectorAll('button')].some((b) => b.textContent?.includes('Save draft'))).toBe(false);
  });

  it('shows an approved change read-only, with a link to its approval', async () => {
    await open({ id: '5' });
    http.expectOne(`${BASE}/5`).flush(saved({ status: 'Approved', mayEdit: false, maySubmit: false, mayCancel: false }));
    http.expectOne(`${BASE}/employees/7/start`).flush(start());
    http.expectOne(`${BASE}/5/history`).flush([]);
    await settle();

    expect(page.querySelector('.page-title')?.textContent).toContain('SC-5');
    expect((page.querySelector('#reason') as HTMLTextAreaElement).disabled).toBe(true);
    expect([...page.querySelectorAll('a')].some((a) => a.getAttribute('href') === '/leave-management/transactions/SchemeChange/5')).toBe(true);
    expect([...page.querySelectorAll('button')].some((b) => b.textContent?.includes('Submit'))).toBe(false);
  });
});
