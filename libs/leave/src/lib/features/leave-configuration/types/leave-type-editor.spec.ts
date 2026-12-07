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
import {
  LOOKUPS,
  buttonWithText,
  chooseRadio,
  leaveType,
  rule,
  selectOption,
  typeInto,
} from './leave-types.testing';
import { LeaveTypeEditorPage } from './leave-type-editor';
import { LeaveType } from './leave-types.models';

describe('LeaveTypeEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveTypeEditorPage>;
  let page: HTMLElement;

  async function create(params: { id?: string; edit?: boolean } = {}): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [LeaveTypeEditorPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        // Dialogs close immediately instead of waiting for an animation jsdom never runs.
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
    fixture = TestBed.createComponent(LeaveTypeEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function loadType(type: LeaveType): Promise<void> {
    http.expectOne('/api/leave/types/lookups').flush(LOOKUPS);
    http.expectOne(`/api/leave/types/${type.id}`).flush(type);
    await render();
  }

  function input(id: string): HTMLInputElement {
    return page.querySelector<HTMLInputElement>(`#${id}`)!;
  }

  /** Material dialogs render in the overlay container on document.body. */
  async function confirmDialog(): Promise<void> {
    await render();
    const confirm = document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary');
    expect(confirm).not.toBeNull();
    confirm!.click();
    await render();
  }

  afterEach(() => {
    http.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  it('opens an existing leave type read-only with an Edit action', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    expect(page.querySelector('h2')?.textContent).toContain('Annual Leave (24)');
    expect(input('description').disabled).toBe(true);
    expect(input('description').value).toBe('Annual Leave (24)');
    expect(page.textContent).toContain('Read-only');
    expect(buttonWithText(page, 'Edit')).toBeTruthy();
    expect(page.querySelector('#effectiveDate')).toBeNull();
    expect(page.querySelector('button[type="submit"]')).toBeNull();
  });

  it('shows the classification colour and calendar abbreviation, following the selection', async () => {
    await create({ id: '5', edit: true });
    await loadType(leaveType());

    const swatch = page.querySelector<HTMLElement>('.colour-swatch');
    expect(swatch?.style.backgroundColor).toBe('rgb(60, 179, 113)'); // #3CB371
    expect(page.querySelector('.classification-display')?.textContent).toContain(
      'Calendar abbreviation A',
    );
    // The colour code itself is not shown, only the swatch.
    expect(page.querySelector('.classification-display')?.textContent).not.toContain('#');

    // A stored value that is not a plain hex colour is never used as a style.
    selectOption(page, 'leaveClassificationId', 'Sick Leave');
    await render();
    expect(page.querySelector('.colour-swatch')).toBeNull();
    expect(page.querySelector('.classification-display')?.textContent).toContain('No colour set');
    expect(page.querySelector('.classification-display')?.textContent).toContain(
      'Calendar abbreviation S',
    );
  });

  it('lists the deduction priorities with amounts in the balance unit', async () => {
    await create({ id: '5' });
    await loadType(leaveType({ balanceUnit: 'Hours' }));

    const row = page.querySelector('.rules-grid tbody tr')!;
    expect(row.textContent).toContain('Non-accumulative');
    expect(row.textContent).toContain('1.3333 hours monthly');
    expect(row.textContent).toContain('Yes (max 5 hours, expires after 180 days)');
    expect(row.textContent).toContain('Full Pay · Commitment');
    expect(page.querySelector('label[for="maxAccumulation"]')?.textContent).toContain('(hours)');
  });

  it('edits, confirms and saves with the record version, showing today as the read-only effective date', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Edit').click();
    await render();
    expect(input('description').disabled).toBe(false);
    expect(page.querySelector('#effectiveDate')?.textContent?.trim()).toBe('13/10/2026');

    typeInto(page, 'maxAccumulation', '30');
    await render();
    buttonWithText(page, 'Submit').click();
    await confirmDialog();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/types/5' });
    expect(request.request.body.version).toBe(leaveType().version);
    expect(request.request.body.maxAccumulation).toBe(30);
    expect(request.request.body.startDate).toBe('2026-07-01');
    expect(request.request.body.endDate).toBeNull();
    request.flush(
      leaveType({
        maxAccumulation: 30,
        modifiedBy: 17,
        modifiedByName: 'Thandi Mokoena',
        modifiedDate: '2026-10-13T09:00:00Z',
      }),
    );
    await render();

    expect(input('description').disabled).toBe(true);
    expect(page.querySelector('.audit-meta')?.textContent).toContain(
      'Last updated by Thandi Mokoena',
    );
  });

  it('opens in edit mode from the list Edit action', async () => {
    await create({ id: '5', edit: true });
    await loadType(leaveType());

    expect(input('description').disabled).toBe(false);
    expect(page.textContent).toContain('Editing');
  });

  it('keeps the type dates around its rules (client check, no request)', async () => {
    await create({ id: '5' });
    await loadType(leaveType({ rules: [rule({ startDate: '2026-08-01' })] }));

    buttonWithText(page, 'Edit').click();
    await render();
    typeInto(page, 'startDate', '01/09/2026');
    await render();
    buttonWithText(page, 'Submit').click();
    await render();

    expect(page.textContent).toContain(
      'Start Date cannot be after the start of Deduction Priority 1 (01/08/2026).',
    );
    expect(document.querySelector('app-confirm-dialog')).toBeNull();
  });

  it('shows the server duplicate-name error on the description field', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Edit').click();
    await render();
    typeInto(page, 'description', 'Sick Leave');
    await render();
    buttonWithText(page, 'Submit').click();
    await confirmDialog();

    http
      .expectOne({ method: 'PUT', url: '/api/leave/types/5' })
      .flush(
        { errors: { description: ['A leave type with this description already exists.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
    await render();

    expect(page.querySelector('#description')?.classList).toContain('error');
    expect(page.textContent).toContain('A leave type with this description already exists.');
  });

  it('explains a concurrent edit and offers a reload', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Edit').click();
    await render();
    typeInto(page, 'maxAccumulation', '31');
    await render();
    buttonWithText(page, 'Submit').click();
    await confirmDialog();
    http
      .expectOne({ method: 'PUT', url: '/api/leave/types/5' })
      .flush(
        { title: 'This leave type was changed by another user after you opened it.' },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    const popup = document.querySelector<HTMLElement>('app-message-dialog')!;
    expect(popup.textContent).toContain('changed by another user');
    buttonWithText(popup, 'Reload').click();
    await render();
    await loadType(leaveType({ maxAccumulation: 40 }));
    expect(input('maxAccumulation').value).toBe('40');
  });

  it('shows the leave type history inline with field changes', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Leave Type History').click();
    http.expectOne('/api/leave/types/5/history').flush([
      {
        id: 2,
        changeType: 'Updated',
        effectiveDate: '2026-10-13',
        changedBy: 23,
        changedByName: 'Sipho Dlamini',
        changedDate: '2026-10-13T09:00:00Z',
        ruleId: null,
        deductionPriority: null,
        ruleDescription: null,
        changes: [{ field: 'Max Accumulation', previousValue: '48', newValue: '30' }],
      },
    ]);
    await render();

    const panel = page.querySelector('app-history-panel')!;
    expect(panel.textContent).toContain('Leave Type History');
    expect(panel.textContent).toContain('Max Accumulation');
    expect(panel.querySelector('.previous')?.textContent).toBe('48');
    expect(panel.querySelector('.new')?.textContent).toBe('30');
    expect(panel.textContent).toContain('Sipho Dlamini');
    expect(panel.textContent).toContain('13/10/2026');
  });

  it('shows the rule history with the deduction priority', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Rule History').click();
    http.expectOne('/api/leave/types/5/rules/history').flush([
      {
        id: 7,
        changeType: 'Deleted',
        effectiveDate: '2026-10-13',
        changedBy: 17,
        changedByName: 'Thandi Mokoena',
        changedDate: '2026-10-13T09:00:00Z',
        ruleId: 12,
        deductionPriority: 2,
        ruleDescription: 'Accumulative',
        changes: [
          {
            field: 'Deduction Priority Description',
            previousValue: 'Accumulative',
            newValue: null,
          },
        ],
      },
    ]);
    await render();

    const panel = page.querySelector('app-history-panel')!;
    expect(panel.textContent).toContain('Deduction Priority History');
    expect(panel.textContent).toContain('Deleted');
    expect(panel.textContent).toContain('Accumulative');
  });

  it('disables the rule actions while the header has unsaved edits', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Edit').click();
    await render();

    expect(buttonWithText(page, 'Add Rule').disabled).toBe(true);
    expect(page.textContent).toContain('Submit or cancel the leave type changes');
  });

  it('deletes a rule after confirmation', async () => {
    await create({ id: '5' });
    await loadType(leaveType());

    page.querySelector<HTMLButtonElement>('button[aria-label="Delete priority 1"]')!.click();
    await confirmDialog();

    http
      .expectOne(
        (request) => request.method === 'DELETE' && request.url === '/api/leave/types/5/rules/11',
      )
      .flush(leaveType({ rules: [] }));
    await render();

    expect(page.textContent).toContain('No deduction priorities yet');
  });

  it('exports the rules grid', async () => {
    const created: string[] = [];
    URL.createObjectURL = vi.fn(() => {
      created.push('blob:export');
      return 'blob:export';
    });
    URL.revokeObjectURL = vi.fn();
    await create({ id: '5' });
    await loadType(leaveType());

    buttonWithText(page, 'Export Excel').click();
    const request = http.expectOne((r) => r.url === '/api/leave/types/5/rules/export');
    expect(request.request.params.get('format')).toBe('xlsx');
    request.flush(new Blob(['xlsx']), {
      headers: { 'Content-Disposition': "attachment; filename*=UTF-8''leave-type-rules.xlsx" },
    });
    await render();

    expect(created).toEqual(['blob:export']);
  });

  describe('create', () => {
    it('requires the mandatory fields before submitting', async () => {
      await create();
      http.expectOne('/api/leave/types/lookups').flush(LOOKUPS);
      await render();

      buttonWithText(page, 'Submit').click();
      await render();

      expect(page.textContent).toContain('Description is required.');
      expect(page.textContent).toContain('Leave Base Type is required.');
      expect(page.textContent).toContain('Balance Unit is required.');
      expect(page.textContent).toContain('Start Date is required.');
    });

    it('shows conditional fields and submits a new leave type', async () => {
      await create();
      http.expectOne('/api/leave/types/lookups').flush(LOOKUPS);
      await render();
      const router = TestBed.inject(Router);
      const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);

      typeInto(page, 'description', ' Family Responsibility ');
      selectOption(page, 'leaveClassificationId', 'Sick Leave');
      chooseRadio(page, 'Calendar Days');
      chooseRadio(page, 'Hours');
      selectOption(page, 'cycleStartBasis', 'Fixed Date');
      await render();
      expect(page.querySelector('#cycleStartDate')).not.toBeNull();
      expect(page.textContent).toContain('Include Public Holidays');
      expect(page.textContent).not.toContain('Display Balance on Payslip');
      expect(page.querySelector('label[for="maxAccumulation"]')?.textContent).toContain('(hours)');
      typeInto(page, 'cycleStartDate', '01/01/2027');
      typeInto(page, 'startDate', '01/07/2026');
      await render();

      buttonWithText(page, 'Submit').click();
      const request = http.expectOne({ method: 'POST', url: '/api/leave/types' });
      expect(request.request.body).toMatchObject({
        description: 'Family Responsibility',
        leaveClassificationId: 2,
        leaveBaseType: 'CalendarDays',
        balanceUnit: 'Hours',
        cycleStartBasis: 'FixedDate',
        cycleStartDate: '2027-01-01',
        cycleLengthMonths: 12,
        startDate: '2026-07-01',
        endDate: null,
      });
      request.flush(leaveType({ id: 9, description: 'Family Responsibility', rules: [] }), {
        status: 201,
        statusText: 'Created',
      });
      await render();

      expect(navigate).toHaveBeenCalledWith(['/configuration/leave/types', 9], {
        replaceUrl: true,
      });
    });
  });
});
