import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, MATERIAL_ANIMATIONS, provideNativeDateAdapter } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { DayFirstDateAdapter } from '../../../core/dates';
import { selectOption, typeInto } from '../../leave-configuration/types/leave-types.testing';
import { LeaveRequestEditorPage } from './leave-request-editor';
import { CaptureContext, CapturePreview, LeaveRequest } from './leave-requests.models';

const CONTEXT: CaptureContext = {
  employee: {
    id: 7,
    empCode: '0049',
    fullName: 'Thandi Mokoena',
    joiningDate: '2015-03-02',
    endDate: '9999-12-31',
    shift: 'Mon–Fri: Normal Working Hours; Sat–Sun: Day Off',
    shiftRotation: 'Normal Hours',
  },
  v2ProcessingActive: true,
  leaveStartDate: '2026-03-01',
  notices: [],
  leaveTypes: [
    {
      id: 18,
      description: 'Annual Leave',
      leaveBaseType: 'WorkingDays',
      includePublicHolidays: false,
      balanceUnit: 'Days',
      allowNegativeBalance: false,
      negativeBalanceLimit: null,
      documentRequired: false,
      allowEncashment: false,
      minEncashment: null,
      maxEncashment: null,
      entitlement: [],
      reasons: [{ id: 3, description: 'Vacation' }],
      balances: [],
    },
  ],
};

const PREVIEW: CapturePreview = {
  canSave: true,
  errors: {},
  warnings: ['Insufficient balance: 4 day(s) more than the employee has available.'],
  totalUnits: 4,
  balanceUnit: 'Days',
  days: [
    { date: '2026-12-14', shiftName: 'Normal Working Hours', scheduledHours: 8, isWorkingDay: true, publicHoliday: null, portion: 1, chargedUnits: 1, exclusion: 'None' },
    { date: '2026-12-16', shiftName: 'Normal Working Hours', scheduledHours: 8, isWorkingDay: true, publicHoliday: 'Day of Reconciliation', portion: 1, chargedUnits: 0, exclusion: 'PublicHoliday' },
  ],
  allocations: [],
  shortfall: 4,
  documentRequired: false,
  documentRequirementReason: null,
  balances: [
    {
      leaveTypeRuleId: 17, deductionPriority: 1, description: 'Accumulative Leave', ruleStartDate: '2026-03-01', ruleEndDate: '9999-12-31',
      opening: 0, accrued: 0, carriedForward: 0, adjusted: 0, taken: 0, forfeited: 0, encashed: 0, pending: 0, balance: 0, available: 0,
    },
  ],
};

function savedRequest(overrides: Partial<LeaveRequest> = {}): LeaveRequest {
  return {
    id: 101, version: 1, employeeId: 7, leaveTypeId: 18, source: 'Hr', status: 'Draft',
    startDate: '2026-12-14', endDate: '2026-12-18', firstDayIsHalfDay: false, lastDayIsHalfDay: false,
    leaveReasonId: 3, leaveReasonDescription: 'Vacation', manualDocumentNumber: null, notes: null,
    leaveBaseType: 'WorkingDays', includePublicHolidays: false, balanceUnit: 'Days', totalUnits: 4, days: [],
    capturedBy: 'Test User', createdDate: '2026-10-20T08:00:00Z', modifiedBy: null, modifiedDate: null,
    cancelledBy: null, cancelledDate: null, cancellationReason: null,
    ...overrides,
  };
}

describe('LeaveRequestEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveRequestEditorPage>;
  let page: HTMLElement;

  async function create(mode: 'hr' | 'self', id?: number): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [LeaveRequestEditorPage],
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
              data: { mode },
              paramMap: convertToParamMap(id ? { id: String(id) } : {}),
              queryParamMap: convertToParamMap({}),
            },
          },
        },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveRequestEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

  afterEach(() => http?.verify());

  it('self-service loads the own employee and shows the calculated days, warnings and balances', async () => {
    await create('self');
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    await render();

    expect(page.textContent).toContain('Thandi Mokoena');
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    typeInto(page, 'startDate', '14/12/2026');
    typeInto(page, 'endDate', '18/12/2026');
    await wait(450);

    const preview = http.expectOne('/api/leave/self-service/preview');
    expect(preview.request.body).toEqual(
      expect.objectContaining({ leaveTypeId: 18, startDate: '2026-12-14', endDate: '2026-12-18', requestId: null }),
    );
    preview.flush(PREVIEW);
    await render();

    expect(page.querySelector('.lr-total-value')?.textContent).toContain('4 days');
    expect(page.querySelector('.lr-balance-figures')?.textContent).toContain('4.00');
    expect(page.textContent).toContain('Day of Reconciliation');
    expect(page.textContent).toContain('Insufficient balance');
    expect(page.querySelector('.lr-balance')?.textContent).toContain('Available');
  });

  it('HR picks the employee, then saves a draft for them', async () => {
    await create('hr');
    await render();

    typeInto(page, 'employeeSearch', 'Thandi');
    await wait(300);
    http.expectOne((r) => r.url === '/api/leave/capture/employees' && r.params.get('search') === 'Thandi').flush([
      { id: 7, empCode: '0049', fullName: 'Thandi Mokoena', endDate: null },
    ]);
    await render();
    page.querySelector<HTMLElement>('.lr-options li')!.click();
    http.expectOne('/api/leave/capture/employees/7/context').flush(CONTEXT);
    await render();

    selectOption(page, 'leaveTypeId', 'Annual Leave');
    await render();   // the reasons of the chosen Leave Type appear straight away
    selectOption(page, 'leaveReasonId', 'Vacation');
    typeInto(page, 'startDate', '14/12/2026');
    typeInto(page, 'endDate', '18/12/2026');
    await wait(450);
    http.expectOne('/api/leave/capture/employees/7/preview').flush(PREVIEW);
    await render();

    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    page.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    const save = http.expectOne('/api/leave/capture/requests');
    expect(save.request.method).toBe('POST');
    expect(save.request.body).toEqual(
      expect.objectContaining({ employeeId: 7, leaveTypeId: 18, leaveReasonId: 3, startDate: '2026-12-14', endDate: '2026-12-18' }),
    );
    save.flush(savedRequest());
  });

  async function fillNewSelfServiceRequest(): Promise<void> {
    await create('self');
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    await render();
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    await render();
    selectOption(page, 'leaveReasonId', 'Vacation');
    typeInto(page, 'startDate', '14/12/2026');
    typeInto(page, 'endDate', '18/12/2026');
    await wait(450);
    http.expectOne('/api/leave/self-service/preview').flush(PREVIEW);
    await render();
  }

  const submitButton = () => [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes('Submit for Approval'))!;
  const draftActions = { canSubmit: true, canEdit: true, canCancel: true, canCancelApproved: false, processingEnabled: true, notice: null };

  it('saves and submits a new request in one click', async () => {
    await fillNewSelfServiceRequest();
    expect(page.textContent).toContain('Save Draft');

    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    submitButton().click();
    http.expectOne('/api/leave/self-service/requests').flush(savedRequest({ source: 'SelfService', actions: draftActions }));
    const submit = http.expectOne('/api/leave/self-service/requests/101/submit');
    expect(submit.request.body).toEqual({ version: 1 });
    submit.flush(savedRequest({ source: 'SelfService', status: 'Submitted', version: 2 }));
    await render();

    expect(navigate).toHaveBeenCalledWith(['/leave-management/my-leave', 101], { replaceUrl: true, state: undefined });
  });

  it('keeps a new request as a draft, with the reason, when it cannot be submitted', async () => {
    await fillNewSelfServiceRequest();

    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    submitButton().click();
    http.expectOne('/api/leave/self-service/requests').flush(savedRequest({ source: 'SelfService', actions: draftActions }));
    http
      .expectOne('/api/leave/self-service/requests/101/submit')
      .flush({ title: 'Insufficient balance.' }, { status: 400, statusText: 'Bad Request' });
    await render();

    expect(navigate).toHaveBeenCalledWith(['/leave-management/my-leave', 101], {
      replaceUrl: true,
      state: { uploadFailures: undefined, submitError: 'The request was saved as a draft, but it could not be submitted: Insufficient balance.' },
    });
  });

  it('queues documents on a new request, flags a mandatory one, and uploads them once the draft is saved', async () => {
    await create('self');
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    await render();
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    await render();
    selectOption(page, 'leaveReasonId', 'Vacation');
    typeInto(page, 'startDate', '14/12/2026');
    typeInto(page, 'endDate', '18/12/2026');
    await wait(450);
    http.expectOne('/api/leave/self-service/preview').flush({
      ...PREVIEW,
      documentRequired: true,
      documentRequirementReason: 'A supporting document is required for 3 or more days of this leave type (4 requested).',
    });
    await render();

    expect(page.textContent).toContain('Required');
    expect(page.textContent).toContain('A supporting document is required based on the Leave Type document configuration.');

    const input = page.querySelector<HTMLInputElement>('input[type=file]')!;
    const file = new File(['%PDF-1.4'], 'sick-note.pdf', { type: 'application/pdf' });
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
    await render();

    expect(page.textContent).toContain('sick-note.pdf');
    expect(page.textContent).toContain('uploaded when you save the draft');
    expect(page.textContent).not.toContain('based on the Leave Type document configuration');

    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    page.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    http.expectOne('/api/leave/self-service/requests').flush(savedRequest({ source: 'SelfService' }));
    const upload = http.expectOne('/api/leave/self-service/requests/101/documents');
    expect((upload.request.body as FormData).get('file')).toBeInstanceOf(File);
    upload.flush({ id: 9, fileName: 'sick-note.pdf', description: null, contentType: 'application/pdf', sizeBytes: 8, replacesDocumentId: null, uploadedBy: 'Test User', uploadedDate: '2026-10-20T08:00:00Z' });
    await render();

    expect(navigate).toHaveBeenCalledWith(['/leave-management/my-leave', 101], { replaceUrl: true, state: undefined });
  });

  it('shows a balance row per deduction priority, Available 0 when negative leave is not allowed, and fills the document description', async () => {
    await create('self');
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    await render();
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    typeInto(page, 'startDate', '14/12/2026');
    typeInto(page, 'endDate', '18/12/2026');
    await wait(450);
    http.expectOne('/api/leave/self-service/preview').flush({
      ...PREVIEW,
      balances: [
        { ...PREVIEW.balances[0], opening: 2, taken: -5, pending: 1, balance: -3, available: -4 },
        { ...PREVIEW.balances[0], leaveTypeRuleId: 19, deductionPriority: 2, description: 'Old cycle', opening: 3, balance: 3, available: 3 },
      ],
    });
    await render();

    const rows = [...page.querySelectorAll('.lr-balance-grid tbody tr')].map((r) => r.textContent ?? '');
    expect(rows[0]).toContain('1. Accumulative Leave');
    expect(rows[0]).toContain('2.00');   // accrued: balance before leave taken
    expect(rows[0]).toContain('5.00');   // taken
    expect(rows[0]).not.toContain('-4.00');   // Annual Leave does not allow negative leave
    expect(rows[1]).toContain('2. Old cycle');
    expect(page.querySelector<HTMLInputElement>('[aria-label="Document type or description"]')!.value).toBe('Annual Leave supporting document');
  });

  it('refuses to queue file types that cannot be uploaded', async () => {
    await create('self');
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    await render();

    const input = page.querySelector<HTMLInputElement>('input[type=file]')!;
    Object.defineProperty(input, 'files', { value: [new File(['x'], 'setup.exe')] });
    input.dispatchEvent(new Event('change'));
    await render();

    const popups = document.querySelectorAll('app-message-dialog');
    expect(popups[popups.length - 1]?.textContent).toContain('Only these file types can be uploaded');
    expect(page.textContent).not.toContain('setup.exe');
  });

  it('a cancelled request is read-only and shows why it was cancelled', async () => {
    await create('hr', 101);
    http
      .expectOne('/api/leave/capture/requests/101')
      .flush(savedRequest({ status: 'Cancelled', cancelledBy: 'Test User', cancelledDate: '2026-10-20T09:00:00Z', cancellationReason: 'Plans changed' }));
    http.expectOne('/api/leave/capture/employees/7/context').flush(CONTEXT);
    http.expectOne('/api/leave/capture/requests/101/documents').flush([]);
    await render();

    expect(page.textContent).toContain('Cancelled');
    expect(page.textContent).toContain('Plans changed');
    expect(page.querySelector<HTMLSelectElement>('#leaveTypeId')!.disabled).toBe(true);
    expect(page.textContent).not.toContain('Save Draft');
    expect(page.textContent).not.toContain('Upload document');
  });
  it('submits a saved draft for approval with its version', async () => {
    const actions = { canSubmit: true, canEdit: true, canCancel: true, canCancelApproved: false, processingEnabled: true, notice: null };
    await create('hr', 101);
    http.expectOne('/api/leave/capture/requests/101').flush(savedRequest({ actions }));
    http.expectOne('/api/leave/capture/employees/7/context').flush(CONTEXT);
    http.expectOne('/api/leave/capture/requests/101/documents').flush([]);
    await render();
    await wait(450);
    http.expectOne('/api/leave/capture/employees/7/preview').flush(PREVIEW);
    await render();

    vi.spyOn(TestBed.inject(MatDialog), 'open').mockReturnValue({ afterClosed: () => of(true) } as never);
    [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes('Submit for Approval'))!.click();
    const submit = http.expectOne('/api/leave/capture/requests/101/submit');
    expect(submit.request.body).toEqual({ version: 1 });
    submit.flush(savedRequest({ status: 'Submitted', version: 2, actions: { ...actions, canSubmit: false, canEdit: true } }));
    await render();

    expect(page.textContent).not.toContain('Submit for Approval');
    expect(page.textContent).toContain('Save & Resubmit');   // still editable until the first approval
    expect(page.textContent).toContain('Cancel Request');
  });

  it('offers the final approver the cancellation of approved leave', async () => {
    await create('hr', 101);
    http.expectOne('/api/leave/capture/requests/101').flush(savedRequest({
      status: 'Approved',
      actions: { canSubmit: false, canEdit: false, canCancel: false, canCancelApproved: true, processingEnabled: true, notice: null },
    }));
    http.expectOne('/api/leave/capture/employees/7/context').flush(CONTEXT);
    http.expectOne('/api/leave/capture/requests/101/documents').flush([]);
    await render();

    expect(page.textContent).toContain('Cancel Approved Leave');
    expect(page.textContent).not.toContain('Cancel Request');
    expect(page.textContent).not.toContain('Save Changes');
  });
});
