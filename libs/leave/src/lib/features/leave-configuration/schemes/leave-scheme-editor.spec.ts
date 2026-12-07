import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import {
  DateAdapter,
  MATERIAL_ANIMATIONS,
  MAT_DATE_LOCALE,
  provideNativeDateAdapter,
} from '@angular/material/core';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';

import { DayFirstDateAdapter } from '../../../core/dates';
import { buttonWithText, selectOption, typeInto } from '../types/leave-types.testing';
import { LeaveSchemeEditorPage } from './leave-scheme-editor';
import { LeaveScheme, defaultLinkEnd, defaultLinkStart } from './leave-schemes.models';
import { CONDITIONS, OPTIONS, link, scheme } from './leave-schemes.testing';

describe('LeaveSchemeEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveSchemeEditorPage>;
  let page: HTMLElement;

  async function create(params: { id?: string; edit?: boolean } = {}): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [LeaveSchemeEditorPage],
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
          useValue: {
            snapshot: {
              paramMap: convertToParamMap(params.id ? { id: params.id } : {}),
              queryParamMap: convertToParamMap(params.edit ? { edit: '1' } : {}),
            },
          },
        },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveSchemeEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function loadScheme(value: LeaveScheme, edit = false): Promise<void> {
    await create({ id: String(value.id), edit });
    http.expectOne('/api/leave/schemes/leave-type-options').flush(OPTIONS);
    http.expectOne('/api/leave/schemes/conditions-of-service').flush(CONDITIONS);
    http.expectOne(`/api/leave/schemes/${value.id}`).flush(value);
    await render();
  }

  function rows(): HTMLTableRowElement[] {
    return Array.from(page.querySelectorAll<HTMLTableRowElement>('.links-grid tbody tr'));
  }

  async function confirmDialog(): Promise<void> {
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();
  }

  afterEach(() => {
    http?.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  it('computes default link dates from today, the scheme and the leave type', () => {
    expect(defaultLinkStart('2026-10-15', '2026-07-01', '2026-01-01')).toBe('2026-10-15');
    expect(defaultLinkStart('2026-10-15', '2026-11-01', '2026-01-01')).toBe('2026-11-01');
    expect(defaultLinkStart('2026-10-15', '2026-11-01', '2027-01-01')).toBe('2027-01-01');
    expect(defaultLinkEnd(null, null)).toBeNull();
    expect(defaultLinkEnd('2027-06-30', '2029-12-31')).toBe('2027-06-30');
  });

  it('opens read-only with the inherited rules of each linked leave type and an Edit action', async () => {
    await loadScheme(scheme());

    expect(page.querySelector<HTMLInputElement>('#description')!.disabled).toBe(true);
    expect(page.textContent).toContain('Read-only');
    expect(page.querySelector('#leaveTypeSelector')).toBeNull();
    const row = rows()[0];
    expect(row.textContent).toContain('Annual Leave');
    expect(row.textContent).toContain('Working Days');
    expect(row.textContent).toContain('P1: 1.3333 days monthly');
    expect(row.textContent).toContain('P1: carry forward max 5 days, forfeits unused');
    expect(row.textContent).toContain('01/07/2026');
    expect(row.textContent).toContain('Open-ended');
    expect(buttonWithText(page, 'Edit')).toBeTruthy();
    expect(buttonWithText(page, 'End Scheme')).toBeTruthy();
    // Scheme details only: no employee type, subtype or condition-of-service fields.
    const labels = Array.from(page.querySelectorAll('.form-section label')).map((label) =>
      label.textContent?.trim(),
    );
    expect(labels).toEqual(['Description *', 'Condition of Service *', 'Start Date *', 'End Date']);
  });

  it('adds a leave type in edit mode with the default start date and saves the full link list', async () => {
    await loadScheme(scheme({ links: [] }), true);

    expect(page.querySelector('#effectiveDate')?.textContent?.trim()).toBe('15/10/2026');
    selectOption(page, 'leaveTypeSelector', 'Sick Leave');
    await render();
    buttonWithText(page, 'Add').click();
    await render();

    expect(rows()).toHaveLength(1);
    expect(page.querySelector<HTMLInputElement>('#linkStart0')!.value).toBe('01/01/2027');
    expect(page.querySelector<HTMLInputElement>('#linkEnd0')!.value).toBe('31/12/2029');

    buttonWithText(page, 'Submit').click();
    await confirmDialog();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/schemes/4' });
    expect(request.request.body).toEqual({
      version: scheme().version,
      description: 'Municipal Staff',
      conditionOfServiceId: 1,
      startDate: '2026-07-01',
      endDate: null,
      links: [
        {
          id: null,
          leaveTypeId: 19,
          startDate: '2027-01-01',
          endDate: '2029-12-31',
          remove: false,
        },
      ],
      confirmation: null,
    });
    request.flush(
      scheme({
        links: [
          link({
            id: 40,
            leaveTypeId: 19,
            startDate: '2027-01-01',
            endDate: '2029-12-31',
            status: 'Future',
            hasTakenEffect: false,
          }),
        ],
      }),
    );
    await render();

    expect(page.textContent).toContain('Read-only');
    expect(rows()[0].textContent).toContain('Future');
  });

  it('keeps link dates inside the scheme and leave type and rejects overlaps (client check, no request)', async () => {
    await loadScheme(scheme(), true);

    typeInto(page, 'linkStart0', '01/06/2026');
    selectOption(page, 'leaveTypeSelector', 'Annual Leave');
    await render();
    expect(page.querySelector('#leaveTypeSelector')?.textContent).not.toContain('Annual Leave'); // already linked open-ended

    buttonWithText(page, 'Submit').click();
    await render();

    expect(rows()[0].textContent).toContain('Annual Leave must fall within the scheme dates.');
    expect(document.querySelector('app-confirm-dialog')).toBeNull();
  });

  it('marks a saved link for removal, shows what will happen, and sends remove=true', async () => {
    await loadScheme(scheme(), true);

    page.querySelector<HTMLButtonElement>('button[aria-label="Remove Annual Leave"]')!.click();
    await render();
    expect(rows()[0].classList).toContain('removed');
    expect(rows()[0].textContent).toContain('Will end on 14/10/2026');

    buttonWithText(page, 'Submit').click();
    await render();
    expect(document.querySelector('app-confirm-dialog')?.textContent).toContain(
      '1 leave type link is removed',
    );
    await confirmDialog();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/schemes/4' });
    expect(request.request.body.links).toEqual([
      { id: 31, leaveTypeId: 18, startDate: '2026-07-01', endDate: null, remove: true },
    ]);
    request.flush(scheme({ links: [link({ endDate: '2026-10-14', status: 'Ended' })] }));
  });

  it('says a future link will be deleted, and undo restores it', async () => {
    await loadScheme(
      scheme({
        links: [link({ startDate: '2027-01-01', status: 'Future', hasTakenEffect: false })],
      }),
      true,
    );

    page.querySelector<HTMLButtonElement>('button[aria-label="Remove Annual Leave"]')!.click();
    await render();
    expect(rows()[0].textContent).toContain('Will be deleted (it has not taken effect)');

    buttonWithText(page, 'Undo').click();
    await render();
    expect(rows()[0].classList).not.toContain('removed');
  });

  it('places server link errors on their row', async () => {
    await loadScheme(scheme(), true);

    buttonWithText(page, 'Submit').click();
    await confirmDialog();
    http.expectOne({ method: 'PUT', url: '/api/leave/schemes/4' }).flush(
      {
        errors: {
          'links[0].startDate': ['Annual Leave is only valid from 01/07/2026.'],
          description: [
            'A leave scheme with this description already exists (including ended schemes).',
          ],
        },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    expect(page.textContent).toContain('Annual Leave is only valid from 01/07/2026.');
    expect(page.textContent).toContain('already exists (including ended schemes)');
  });

  it('explains a concurrent edit and offers a reload', async () => {
    await loadScheme(scheme(), true);

    buttonWithText(page, 'Submit').click();
    await confirmDialog();
    http
      .expectOne({ method: 'PUT', url: '/api/leave/schemes/4' })
      .flush(
        { title: 'This leave scheme was changed by another user after you opened it.' },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    const popup = document.querySelector<HTMLElement>('app-message-dialog')!;
    expect(popup.textContent).toContain('changed by another user');
    buttonWithText(popup, 'Reload').click();
    await render();
    http.expectOne('/api/leave/schemes/leave-type-options').flush(OPTIONS);
    http.expectOne('/api/leave/schemes/conditions-of-service').flush(CONDITIONS);
    http
      .expectOne('/api/leave/schemes/4')
      .flush(scheme({ description: 'Municipal Staff (renamed)' }));
    await render();
    expect(page.querySelector('h2')?.textContent).toContain('Municipal Staff (renamed)');
  });

  it("previews the impact on employees' additional Leave Types and resubmits with the confirmation", async () => {
    await loadScheme(scheme(), true);

    buttonWithText(page, 'Submit').click();
    await confirmDialog();
    http.expectOne({ method: 'PUT', url: '/api/leave/schemes/4' }).flush(
      {
        title: 'This change affects additional Leave Types.',
        impact: {
          token: 'S1',
          requiresResolution: false,
          items: [
            {
              employeeId: 7,
              employeeName: 'Thandi Mokoena',
              extraId: 101,
              leaveTypeId: 18,
              leaveType: 'Annual Leave',
              startDate: '2026-07-01',
              endDate: '9999-12-31',
              kind: 'Superseded',
              providedBy: 'Municipal Staff',
            },
            {
              employeeId: 8,
              employeeName: 'Sipho Dlamini',
              extraId: 102,
              leaveTypeId: 18,
              leaveType: 'Annual Leave',
              startDate: '2026-07-01',
              endDate: '9999-12-31',
              kind: 'Superseded',
              providedBy: 'Municipal Staff',
            },
          ],
        },
      },
      { status: 428, statusText: 'Precondition Required' },
    );
    await render();

    const dialog = document.querySelector('app-extras-impact-dialog')!;
    expect(dialog.textContent).toContain('Sipho Dlamini');
    buttonWithText(dialog, 'Confirm and save').click();
    await render();

    const confirmed = http.expectOne({ method: 'PUT', url: '/api/leave/schemes/4' });
    expect(confirmed.request.body.confirmation).toEqual({
      token: 'S1',
      resolutions: [],
      changeReason: null,
    });
    confirmed.flush(scheme());
    await render();
    expect(page.textContent).toContain('Read-only');
  });

  it('ends the scheme after confirming its last day', async () => {
    await loadScheme(scheme());

    buttonWithText(page, 'End Scheme').click();
    await render();
    const input = document.querySelector<HTMLInputElement>('#schemeEndDate')!;
    expect(input.value).toBe('15/10/2026');
    input.value = '31/12/2026';
    input.dispatchEvent(new Event('input'));
    document
      .querySelector<HTMLButtonElement>('app-end-scheme-dialog button[type="submit"]')!
      .click();
    await render();

    const request = http.expectOne({ method: 'POST', url: '/api/leave/schemes/4/end' });
    expect(request.request.body).toEqual({
      version: scheme().version,
      endDate: '2026-12-31',
      confirmation: null,
    });
    request.flush(scheme({ endDate: '2026-12-31', links: [link({ endDate: '2026-12-31' })] }));
    await render();

    expect(page.textContent).toContain('31/12/2026');
  });

  it('shows header and leave type changes in one history panel', async () => {
    await loadScheme(scheme());

    buttonWithText(page, 'History').click();
    http.expectOne('/api/leave/schemes/4/history').flush([
      {
        key: 'L2',
        source: 'LeaveType',
        changeType: 'Removed',
        effectiveDate: '2026-10-15',
        changedBy: 17,
        changedByName: 'Thandi Mokoena',
        changedDate: '2026-10-15T09:00:00Z',
        leaveTypeId: 18,
        leaveType: 'Annual Leave',
        changes: [{ field: 'End Date', previousValue: 'Open-ended', newValue: '14/10/2026' }],
      },
      {
        key: 'S1',
        source: 'Scheme',
        changeType: 'Created',
        effectiveDate: '2026-10-15',
        changedBy: 17,
        changedByName: 'Thandi Mokoena',
        changedDate: '2026-10-15T08:00:00Z',
        leaveTypeId: null,
        leaveType: null,
        changes: [{ field: 'Description', previousValue: null, newValue: 'Municipal Staff' }],
      },
    ]);
    await render();

    const panel = page.querySelector('app-history-panel')!;
    expect(panel.textContent).toContain('Leave Scheme History');
    expect(panel.querySelector('th:nth-child(3)')?.textContent).toBe('Leave Type');
    expect(panel.textContent).toContain('Removed');
    expect(panel.textContent).toContain('Annual Leave');
    expect(panel.textContent).toContain('Scheme details');
    expect(panel.textContent).toContain('14/10/2026');
  });

  it('offers enabled conditions of service plus the scheme’s current one, and requires a choice', async () => {
    await loadScheme(scheme({ conditionOfServiceId: 9 }), true);

    const select = page.querySelector<HTMLSelectElement>('#conditionOfServiceId')!;
    const texts = Array.from(select.options).map((option) => option.text.trim());
    expect(texts).toEqual([
      'Select…',
      'SALGBC – Bargaining Council Agreement',
      'SnrManager – Senior Managers',
      'Old – Retired Conditions (disabled)',
    ]);
    expect(select.selectedOptions[0].text).toContain('Old – Retired Conditions');

    select.selectedIndex = 0;
    select.dispatchEvent(new Event('change'));
    buttonWithText(page, 'Submit').click();
    await render();

    expect(page.textContent).toContain('Condition of Service is required.');
    expect(document.querySelector('app-confirm-dialog')).toBeNull();
  });

  it('creates a scheme with its leave types and opens it', async () => {
    await create();
    http.expectOne('/api/leave/schemes/leave-type-options').flush(OPTIONS);
    http.expectOne('/api/leave/schemes/conditions-of-service').flush(CONDITIONS);
    await render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    typeInto(page, 'description', ' Councillors ');
    typeInto(page, 'startDate', '01/11/2030');
    selectOption(page, 'conditionOfServiceId', 'SnrManager');
    await render();
    selectOption(page, 'leaveTypeSelector', 'Annual Leave');
    await render();
    buttonWithText(page, 'Add').click();
    await render();
    expect(page.querySelector<HTMLInputElement>('#linkStart0')!.value).toBe('01/11/2030');

    buttonWithText(page, 'Submit').click();
    const request = http.expectOne({ method: 'POST', url: '/api/leave/schemes' });
    expect(request.request.body).toEqual({
      description: 'Councillors',
      conditionOfServiceId: 2,
      startDate: '2030-11-01',
      endDate: null,
      links: [{ id: null, leaveTypeId: 18, startDate: '2030-11-01', endDate: null, remove: false }],
    });
    request.flush(scheme({ id: 9, description: 'Councillors' }), {
      status: 201,
      statusText: 'Created',
    });
    await render();

    expect(navigate).toHaveBeenCalledWith(['/configuration/leave/schemes', 9], {
      replaceUrl: true,
    });
  });
});
