import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import {
  DateAdapter,
  MATERIAL_ANIMATIONS,
  MAT_DATE_LOCALE,
  provideNativeDateAdapter,
} from '@angular/material/core';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';

import { DayFirstDateAdapter } from '../../../core/dates';
import {
  buttonWithText,
  chooseRadio,
  selectOption,
  typeInto,
} from '../../leave-configuration/types/leave-types.testing';
import { EmployeeAssignmentPage } from './employee-assignment-page';
import type { ExtrasImpact } from '../../../shared/extras-impact';
import {
  AssignmentRow,
  EmployeeAssignmentDetail,
  EmployeeLeaveItem,
  ExtraRow,
} from './employee-schemes.models';

const URL = '/api/leave/employee-schemes/7';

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
    employeeSubtype: 'Permanent',
    conditionOfServiceId: 1,
    conditionOfService: 'SALGBC',
    shift: 'Mon–Fri: Normal Working Hours; Sat–Sun: Day Off',
    shiftRotation: 'Normal Hours',
    rotationWeek: 'Week 1',
    communicationMethods: ['Print', 'Email'],
    emailAddress: 'thandi@example.com',
    cellNumber: null,
    state: 'NotConfigured',
    evaluationDate: '2026-10-19',
    currentAssignment: null,
    nextAssignmentStart: null,
    paused: false,
    reasons: [],
    notes: [],
    extraLeaveTypes: [],
    ...overrides,
  };
}

function row(overrides: Partial<AssignmentRow> = {}): AssignmentRow {
  return {
    id: 10,
    version: 5,
    assignmentType: 'Scheme',
    leaveSchemeId: 8,
    leaveScheme: 'Municipal Staff',
    startDate: '2026-10-01',
    endDate: null,
    reason: null,
    status: 'Active',
    createdBy: 1,
    createdByName: 'Admin',
    createdDate: '2026-10-19T08:00:00Z',
    modifiedBy: null,
    modifiedByName: null,
    modifiedDate: null,
    ...overrides,
  };
}

function detail(overrides: Partial<EmployeeAssignmentDetail> = {}): EmployeeAssignmentDetail {
  return {
    employee: employee(),
    assignments: [],
    schemes: [
      {
        id: 8,
        description: 'Municipal Staff',
        conditionOfServiceId: 1,
        startDate: '2026-01-01',
        endDate: null,
        matchesConditionOfService: true,
      },
      {
        id: 9,
        description: 'Senior Managers',
        conditionOfServiceId: 2,
        startDate: '2026-01-01',
        endDate: null,
        matchesConditionOfService: false,
      },
    ],
    mode: { isV2: false, keyName: 'LeaveProcessingVersion', storedValue: null },
    v2StartDate: '2026-10-01',
    today: '2026-10-19',
    directChangesAllowed: true,
    directChangesMessage: null,
    schemeLeaveTypes: [],
    extras: [],
    leaveTypeOptions: [
      {
        id: 11,
        description: 'Long Service Leave',
        startDate: '2026-01-01',
        endDate: null,
        appliesToEmployee: true,
        abbreviation: 'LS',
        color: '#66ff00',
      },
      {
        id: 12,
        description: 'Paternity Leave',
        startDate: '2026-01-01',
        endDate: null,
        appliesToEmployee: false,
        abbreviation: 'P',
        color: null,
      },
    ],
    ...overrides,
  };
}

describe('EmployeeAssignmentPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<EmployeeAssignmentPage>;
  let page: HTMLElement;

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function load(data = detail()): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [EmployeeAssignmentPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ id: '7' }) } },
        },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(EmployeeAssignmentPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne(URL).flush(data);
    await render();
    flushCycleStarts();
    await render();
  }

  /** The Cycle Start Dates panel loads its own data (cycle-starts-section.spec.ts covers it). */
  function flushCycleStarts(): void {
    http.match(`${URL}/cycle-starts`).forEach((request) =>
      request.flush({ employeeId: 7, joiningDate: '2015-03-01', rows: [], options: [], history: [] }),
    );
  }

  function submit(): void {
    page.querySelector<HTMLFormElement>('form.assignment-form')!.dispatchEvent(new Event('submit'));
  }

  afterEach(() => {
    if (http) {
      flushCycleStarts();
    }
    http?.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  it('shows the Payroll values read-only and the legacy-mode preparation notice', async () => {
    await load();

    expect(page.textContent).toContain('Thandi Mokoena');
    expect(page.textContent).toContain('Rotation pattern');
    expect(page.textContent).toContain('Mon–Fri: Normal Working Hours');
    expect(page.textContent).toContain('legacy mode');
    expect(page.textContent).toContain('No assignments yet');
  });

  it('shows the communication methods, email address and cell number from the employee master', async () => {
    await load();

    const banner = page.querySelector('app-employee-banner')?.textContent ?? '';
    expect(banner).toContain('Communication');
    expect(banner).toContain('Print, Email');
    expect(banner).toContain('thandi@example.com');
    expect(banner).toContain('Cell Number');
    expect(page.querySelector('app-employee-banner dd.missing')?.textContent).toContain('Not captured');
  });

  it('shows the leave balances per deduction priority on their own tab', async () => {
    await load();
    expect(page.querySelector('app-employee-balances-tab')).toBeNull();   // loaded only when opened

    [...page.querySelectorAll<HTMLButtonElement>('.ws-tab')].find((b) => b.textContent?.includes('Leave Balances'))!.click();
    await render();
    const rule = {
      leaveTypeRuleId: 17, ruleStartDate: '2026-10-01', ruleEndDate: '9999-12-31', accrued: 0, carriedForward: 0, adjusted: 0, forfeited: 0, encashed: 0,
    };
    http.expectOne(`${URL}/balances`).flush({
      leaveStartDate: '2026-10-01',
      notices: [],
      leaveTypes: [
        {
          id: 18, description: 'Annual Leave', balanceUnit: 'Days', allowNegativeBalance: false, negativeBalanceLimit: null,
          balances: [
            { ...rule, deductionPriority: 1, description: 'Accumulative Leave', opening: 20, taken: -3, pending: 2, balance: 17, available: 15 },
            { ...rule, leaveTypeRuleId: 19, deductionPriority: 2, description: 'Old cycle', opening: 5, taken: 0, pending: 0, balance: 5, available: 5 },
          ],
        },
      ],
    });
    await render();

    const tab = page.querySelector('app-employee-balances-tab')!;
    expect(tab.textContent).toContain('20.00 days available');
    const rows = [...tab.querySelectorAll('tbody tr')].map((r) => r.textContent ?? '');
    expect(rows[0]).toContain('1. Accumulative Leave');
    expect(rows[0]).toContain('3.00');   // taken, shown positive
    expect(rows[1]).toContain('2. Old cycle');
    expect(tab.querySelector('tfoot')?.textContent).toContain('25.00');   // total opening
    expect(page.textContent).not.toContain('Assignment Periods');
  });

  it('shows the current scheme, entitlement and colour-coded Leave Types', async () => {
    const current = row();
    await load(
      detail({
        employee: employee({
          state: 'Assigned',
          currentAssignment: { ...current, reason: null },
        }),
        assignments: [current],
        schemeLeaveTypes: [
          {
            leaveTypeId: 1,
            description: 'Annual',
            abbreviation: 'AL',
            color: '#00BCD4',
            appliesToEmployee: true,
          },
          {
            leaveTypeId: 2,
            description: 'Paternity',
            abbreviation: 'P',
            color: 'javascript:x',
            appliesToEmployee: false,
          },
        ],
      }),
    );

    const card = page.querySelector('app-scheme-assignment-card')!;
    expect(card.textContent).toContain('Municipal Staff');
    expect(card.textContent).toContain('Entitled');
    const chips = Array.from(card.querySelectorAll<HTMLElement>('.chip'));
    expect(chips.map((chip) => chip.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Annual (AL)',
      'Paternity (P)',
    ]);
    expect(chips[0].style.getPropertyValue('--c')).toBe('#00BCD4');
    expect(chips[1].style.getPropertyValue('--c')).toBe('#64748b');
    expect(chips[1].classList).toContain('na');
    expect(page.querySelector('app-employee-banner')?.textContent).toContain('TM');
  });

  it('adds an initial scheme assignment, offering only Condition of Service schemes', async () => {
    await load();
    buttonWithText(page, 'Add Assignment').click();
    await render();

    const options = Array.from(page.querySelectorAll<HTMLOptionElement>('#leaveSchemeId option'));
    expect(options.map((option) => option.text)).not.toContain(
      expect.stringContaining('Senior Managers'),
    );
    expect(page.querySelector('label[for="reason"] .required')).toBeNull();

    selectOption(page, 'leaveSchemeId', 'Municipal Staff');
    typeInto(page, 'startDate', '19/10/2026');
    await render();
    submit();
    await render();

    const request = http.expectOne(`${URL}/assignments`);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({
      assignmentType: 'Scheme',
      leaveSchemeId: 8,
      startDate: '2026-10-19',
      endDate: null,
      reason: null,
    });
    request.flush(
      detail({
        employee: employee({ state: 'Assigned' }),
        assignments: [row({ startDate: '2026-10-19' })],
      }),
    );
    await render();

    expect(page.querySelector('form.assignment-form')).toBeNull();
    expect(page.textContent).toContain('from 19/10/2026');
  });

  it('does not require a reason for a backdated scheme assignment', async () => {
    await load(detail({ assignments: [row({ endDate: '2026-10-09' })] }));
    buttonWithText(page, 'Add Assignment').click();
    await render();
    selectOption(page, 'leaveSchemeId', 'Municipal Staff');
    typeInto(page, 'startDate', '10/10/2026');
    await render();

    expect(page.querySelector('label[for="reason"] .required')).toBeNull();
    submit();
    await render();

    expect(http.expectOne(`${URL}/assignments`).request.body).toMatchObject({
      startDate: '2026-10-10',
      reason: null,
    });
  });

  it('requires a reason for a Not Entitled decision', async () => {
    await load();
    buttonWithText(page, 'Add Assignment').click();
    await render();
    chooseRadio(page, 'Not Entitled');
    typeInto(page, 'startDate', '19/10/2026');
    await render();

    expect(page.querySelector('label[for="reason"] .required')).not.toBeNull();
    submit();
    await render();

    expect(document.querySelector('app-message-dialog')?.textContent).toContain('Correct the highlighted fields');
    http.expectNone(`${URL}/assignments`);
  });

  it('records a Not Entitled decision only with a reason', async () => {
    await load();
    buttonWithText(page, 'Add Assignment').click();
    await render();
    chooseRadio(page, 'Not Entitled');
    await render();

    expect(page.querySelector('#leaveSchemeId')).toBeNull();
    typeInto(page, 'startDate', '19/10/2026');
    typeInto(page, 'reason', 'Contractor on fixed fee');
    await render();
    submit();
    await render();

    expect(http.expectOne(`${URL}/assignments`).request.body).toEqual({
      assignmentType: 'NotEntitled',
      leaveSchemeId: null,
      startDate: '2026-10-19',
      endDate: null,
      reason: 'Contractor on fixed fee',
    });
  });

  it('corrects an assignment after confirmation, sending the version and change reason', async () => {
    await load(detail({ assignments: [row()] }));
    page.querySelector<HTMLButtonElement>('button[title="Correct"]')!.click();
    await render();
    typeInto(page, 'endDate', '31/12/2026');
    typeInto(page, 'changeReason', 'Contract ends');
    await render();
    submit();
    await render();

    expect(document.querySelector('app-confirm-dialog')?.textContent).toContain(
      'Correct assignment',
    );
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    const request = http.expectOne(`${URL}/assignments/10`);
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({
      assignmentType: 'Scheme',
      leaveSchemeId: 8,
      startDate: '2026-10-01',
      endDate: '2026-12-31',
      reason: null,
      version: 5,
      changeReason: 'Contract ends',
      confirmation: null,
    });
  });

  it('cancels an assignment with a mandatory reason instead of deleting it', async () => {
    await load(detail({ assignments: [row()] }));
    page.querySelector<HTMLButtonElement>('button[title="Cancel"]')!.click();
    await render();

    const dialog = document.querySelector('app-cancel-assignment-dialog')!;
    dialog.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    await render();
    expect(dialog.textContent).toContain('A reason for cancelling is required.');

    typeInto(dialog, 'cancelReason', 'Captured in error');
    dialog.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    await render();

    const request = http.expectOne(`${URL}/assignments/10/cancel`);
    expect(request.request.body).toEqual({ version: 5, changeReason: 'Captured in error' });
    request.flush(detail({ assignments: [row({ status: 'Cancelled' })] }));
    await render();
    expect(page.querySelector('tr.cancelled')).not.toBeNull();
    expect(page.querySelector('button[title="Cancel"]')).toBeNull();
  });

  it('shows a conflict in a pop-up with a reload action', async () => {
    await load();
    buttonWithText(page, 'Add Assignment').click();
    await render();
    selectOption(page, 'leaveSchemeId', 'Municipal Staff');
    typeInto(page, 'startDate', '19/10/2026');
    await render();
    submit();
    await render();

    http
      .expectOne(`${URL}/assignments`)
      .flush(
        { detail: 'Another user changed this employee.' },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    const popup = document.querySelector('app-message-dialog')!;
    expect(popup.textContent).toContain('The assignment was changed by another user.');
    expect(page.querySelector('.form-banner-error')).toBeNull();
    buttonWithText(popup, 'Reload').click();
    await render();
    http.expectOne(URL).flush(detail());
  });

  it('blocks direct changes once balances or transactions exist', async () => {
    await load(
      detail({
        assignments: [row()],
        directChangesAllowed: false,
        directChangesMessage: 'Leave balances exist; use the transition workflow.',
      }),
    );

    expect(page.textContent).toContain('use the transition workflow');
    expect(page.textContent).not.toContain('Add Assignment');
    expect(page.querySelector('button[title="Correct"]')).toBeNull();
  });

  function extra(overrides: Partial<ExtraRow> = {}): ExtraRow {
    return {
      id: 101,
      version: 9,
      leaveTypeId: 11,
      leaveType: 'Long Service Leave',
      abbreviation: 'LS',
      color: '#66ff00',
      startDate: '2026-10-19',
      endDate: '2026-12-31',
      reason: 'Council resolution',
      status: 'Active',
      supersededBy: null,
      splitFromId: null,
      isCurrent: true,
      createdBy: 1,
      createdByName: 'Admin',
      createdDate: '2026-10-19T08:00:00Z',
      modifiedBy: null,
      modifiedByName: null,
      modifiedDate: null,
      ...overrides,
    };
  }

  const impact: ExtrasImpact = {
    token: 'T1',
    requiresResolution: false,
    items: [
      {
        employeeId: 7,
        employeeName: 'Thandi Mokoena',
        extraId: null,
        leaveTypeId: 11,
        leaveType: 'Long Service Leave',
        startDate: '2026-10-19',
        endDate: '2026-12-31',
        kind: 'StaysActive',
        providedBy: null,
      },
      {
        employeeId: 7,
        employeeName: 'Thandi Mokoena',
        extraId: null,
        leaveTypeId: 11,
        leaveType: 'Long Service Leave',
        startDate: '2027-01-01',
        endDate: '2027-03-31',
        kind: 'Superseded',
        providedBy: 'Municipal Staff',
      },
    ],
  };

  it('adds an additional Leave Type, confirming the previewed split before saving', async () => {
    await load(detail({ employee: employee({ state: 'Assigned' }), assignments: [row()] }));
    buttonWithText(page, 'Add Leave Type').click();
    await render();

    const options = Array.from(
      page.querySelectorAll<HTMLOptionElement>('#extraLeaveTypeId option'),
    );
    expect(options.map((o) => o.text)).not.toContain('Paternity Leave');
    selectOption(page, 'extraLeaveTypeId', 'Long Service Leave');
    typeInto(page, 'extraStartDate', '19/10/2026');
    typeInto(page, 'extraReason', 'Council resolution');
    await render();
    page.querySelector<HTMLFormElement>('form.extra-form')!.dispatchEvent(new Event('submit'));
    await render();

    const first = http.expectOne(`${URL}/extras`);
    expect(first.request.body).toEqual({
      leaveTypeId: 11,
      startDate: '2026-10-19',
      endDate: null,
      reason: 'Council resolution',
      confirmation: null,
    });
    first.flush(
      { title: 'Review the impact.', impact },
      { status: 428, statusText: 'Precondition Required' },
    );
    await render();

    const dialog = document.querySelector('app-extras-impact-dialog')!;
    expect(dialog.textContent).toContain('Superseded: provided by Municipal Staff');
    buttonWithText(dialog, 'Confirm and save').click();
    await render();

    const confirmed = http.expectOne(`${URL}/extras`);
    expect(confirmed.request.body.confirmation).toEqual({
      token: 'T1',
      resolutions: [],
      changeReason: null,
    });
    confirmed.flush(
      detail({
        employee: employee({ state: 'Assigned' }),
        assignments: [row()],
        extras: [
          extra(),
          extra({
            id: 102,
            startDate: '2027-01-01',
            endDate: '2027-03-31',
            status: 'Superseded',
            supersededBy: 'Municipal Staff',
            splitFromId: 101,
            isCurrent: false,
          }),
        ],
      }),
    );
    await render();

    expect(page.querySelector('app-extra-leave-types-section')?.textContent).toContain(
      'Superseded by Municipal Staff',
    );
    expect(page.querySelector('app-scheme-assignment-card .chip.extra')?.textContent).toContain(
      '+ Long Service Leave',
    );
  });

  it('requires a resolution and reason when a correction removes the scheme coverage of a superseded segment', async () => {
    await load(
      detail({
        assignments: [row()],
        extras: [extra({ id: 102, status: 'Superseded', supersededBy: 'Municipal Staff' })],
      }),
    );
    page
      .querySelector<HTMLButtonElement>(
        'app-employee-assignment-page button[title="Correct"], button[title="Correct"]',
      )!
      .click();
    await render();
    typeInto(page, 'changeReason', 'Moved scheme');
    await render();
    submit();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    http.expectOne(`${URL}/assignments/10`).flush(
      {
        title: 'Review the impact.',
        impact: {
          token: 'T2',
          requiresResolution: true,
          items: [{ ...impact.items[1], extraId: 102, kind: 'CoverageLost', providedBy: null }],
        },
      },
      { status: 428, statusText: 'Precondition Required' },
    );
    await render();

    const dialog = document.querySelector('app-extras-impact-dialog')!;
    buttonWithText(dialog, 'Confirm and save').click();
    await render();
    expect(dialog.textContent).toContain('Choose Reinstate or Cancel');

    chooseRadio(dialog, 'Reinstate');
    await render();
    buttonWithText(dialog, 'Confirm and save').click();
    await render();
    expect(dialog.textContent).toContain('A reason is required');

    typeInto(dialog, 'impactReason', 'Keep the entitlement');
    await render();
    buttonWithText(dialog, 'Confirm and save').click();
    await render();

    expect(http.expectOne(`${URL}/assignments/10`).request.body.confirmation).toEqual({
      token: 'T2',
      resolutions: [{ extraId: 102, action: 'Reinstate' }],
      changeReason: 'Keep the entitlement',
    });
  });

  it('cancels an additional Leave Type with a reason', async () => {
    await load(detail({ assignments: [row()], extras: [extra()] }));
    page
      .querySelector<HTMLButtonElement>('app-extra-leave-types-section button[title="Cancel"]')!
      .click();
    await render();

    const dialog = document.querySelector('app-cancel-assignment-dialog')!;
    expect(dialog.textContent).toContain('Cancel additional Leave Type');
    typeInto(dialog, 'cancelReason', 'Not approved');
    dialog.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    await render();

    expect(http.expectOne(`${URL}/extras/101/cancel`).request.body).toEqual({
      version: 9,
      changeReason: 'Not approved',
    });
  });
});
