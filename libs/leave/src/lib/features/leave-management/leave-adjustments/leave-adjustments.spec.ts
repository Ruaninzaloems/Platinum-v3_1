import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, MATERIAL_ANIMATIONS, provideNativeDateAdapter } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { AuthService } from '../../../core/auth/auth.service';
import { DayFirstDateAdapter } from '../../../core/dates';
import { selectOption, typeInto } from '../../leave-configuration/types/leave-types.testing';
import { CaptureContext, RuleBalance } from '../leave-requests/leave-requests.models';
import { LeaveAdjustmentEditorPage } from './leave-adjustment-editor';
import { LeaveAdjustmentListPage } from './leave-adjustment-list';
import { AdjustmentContext, AdjustmentPreview, LeaveAdjustment, LeaveAdjustmentSummary } from './leave-adjustments.models';

function rule(id: number, priority: number, description: string, available: number): RuleBalance {
  return {
    leaveTypeRuleId: id, deductionPriority: priority, description, ruleStartDate: '2026-03-01', ruleEndDate: '9999-12-31',
    opening: available, accrued: 0, carriedForward: 0, adjusted: 0, taken: 0, forfeited: 0, encashed: 0, pending: 0,
    balance: available, available,
  };
}

const CONTEXT: CaptureContext = {
  employee: { id: 7, empCode: '0049', fullName: 'Thandi Mokoena', joiningDate: '2015-03-02', endDate: null, shift: null, shiftRotation: null },
  v2ProcessingActive: true,
  leaveStartDate: '2026-03-01',
  notices: [],
  leaveTypes: [
    {
      id: 18, description: 'Annual Leave', leaveBaseType: 'WorkingDays', includePublicHolidays: false, balanceUnit: 'Days',
      allowNegativeBalance: false, negativeBalanceLimit: null, documentRequired: false,
      allowEncashment: true, minEncashment: 1, maxEncashment: 10,
      entitlement: [], reasons: [],
      // Listed out of order: the page still defaults to deduction priority 1.
      balances: [rule(19, 2, 'Accumulated (old)', 4), rule(17, 1, 'Current cycle', 6)],
    },
  ],
};

const WITH_OPENING: AdjustmentContext = { context: CONTEXT, mayCaptureOpeningBalances: true };
const WITHOUT_OPENING: AdjustmentContext = { context: CONTEXT, mayCaptureOpeningBalances: false };

function preview(overrides: Partial<AdjustmentPreview> = {}): AdjustmentPreview {
  return {
    canSave: true, errors: {}, warnings: [], balances: CONTEXT.leaveTypes[0].balances,
    targetRuleId: 17, currentBalance: 6, newBalance: 3, ...overrides,
  };
}

function saved(overrides: Partial<LeaveAdjustment> = {}): LeaveAdjustment {
  return {
    id: 101, documentNumber: 'LA-101', version: 1, employeeId: 7, adjustmentType: 'Adjustment', leaveTypeId: 18, leaveTypeRuleId: 17,
    units: 2, balanceUnit: 'Days', effectiveDate: '2026-05-01', reason: 'Correction', manualDocumentNumber: null, source: 'Page',
    status: 'Draft', decisionBy: null, decisionDate: null, decisionReason: null, capturedById: 42, capturedBy: 'Test User',
    createdDate: '2026-10-21T08:00:00Z', modifiedBy: null, modifiedDate: null, cancelledBy: null, cancelledDate: null, cancellationReason: null,
    ...overrides,
  };
}

const providers = (id?: number) => [
  provideHttpClient(),
  provideHttpClientTesting(),
  provideRouter([]),
  provideNativeDateAdapter(),
  { provide: DateAdapter, useClass: DayFirstDateAdapter },
  { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
  { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
  {
    provide: ActivatedRoute,
    useValue: { snapshot: { data: {}, paramMap: convertToParamMap(id ? { id: String(id) } : {}), queryParamMap: convertToParamMap({}) } },
  },
];

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

describe('LeaveAdjustmentEditorPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveAdjustmentEditorPage>;
  let page: HTMLElement;

  async function create(id?: number): Promise<void> {
    await TestBed.configureTestingModule({ imports: [LeaveAdjustmentEditorPage], providers: providers(id) }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).user.set({ userId: 42, userName: 'test', firstName: 'Test', lastName: 'User', displayName: 'Test User' });
    fixture = TestBed.createComponent(LeaveAdjustmentEditorPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  async function chooseThandi(context: AdjustmentContext): Promise<void> {
    typeInto(page, 'employeeSearch', 'Thandi');
    await wait(300);
    http.expectOne((r) => r.url === '/api/leave/adjustments/employees' && r.params.get('search') === 'Thandi').flush([
      { id: 7, empCode: '0049', fullName: 'Thandi Mokoena', endDate: null },
    ]);
    await render();
    page.querySelector<HTMLElement>('.lr-options li')!.click();
    http.expectOne('/api/leave/adjustments/employees/7/context').flush(context);
    await render();
  }

  afterEach(() => http?.verify());

  it('saves a new opening balance as a draft at the leave start date on priority 1, with its documents', async () => {
    await create();
    await render();
    await chooseThandi(WITH_OPENING);

    selectOption(page, 'adjustmentType', 'Opening Balance');
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    await render();
    expect(page.querySelector<HTMLSelectElement>('#leaveTypeRuleId')!.selectedOptions[0].textContent).toContain('1. Current cycle');
    expect(page.querySelector<HTMLInputElement>('#effectiveDate')!.disabled).toBe(true);
    expect(page.querySelector<HTMLInputElement>('#effectiveDate')!.value).toBe('01/03/2026');

    typeInto(page, 'units', '12.5');
    typeInto(page, 'reason', 'Cut-over balance');
    await wait(450);
    const check = http.expectOne('/api/leave/adjustments/employees/7/preview');
    expect(check.request.body).toEqual(
      expect.objectContaining({ adjustmentType: 'OpeningBalance', leaveTypeRuleId: 17, units: 12.5, effectiveDate: '2026-03-01', adjustmentId: null }),
    );
    check.flush(preview({ newBalance: 18.5 }));
    await render();

    expect(page.textContent).toContain('Save Draft');
    expect(page.textContent).not.toContain('Post Opening Balance');   // only a saved draft is posted
    expect(page.querySelector('.la-target')?.textContent).toContain('+12.50');

    const input = page.querySelector<HTMLInputElement>('input[type=file]')!;
    Object.defineProperty(input, 'files', { value: [new File(['%PDF-1.4'], 'schedule.pdf', { type: 'application/pdf' })] });
    input.dispatchEvent(new Event('change'));
    await render();
    expect(page.textContent).toContain('schedule.pdf');
    expect(page.querySelector('.la-target')?.textContent).toContain('18.50');

    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    page.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    const save = http.expectOne('/api/leave/adjustments');
    expect(save.request.method).toBe('POST');
    expect(save.request.body).toEqual(expect.objectContaining({ employeeId: 7, adjustmentType: 'OpeningBalance', units: 12.5 }));
    save.flush(saved({ adjustmentType: 'OpeningBalance', status: 'Draft', units: 12.5, effectiveDate: '2026-03-01' }));
    const upload = http.expectOne('/api/leave/adjustments/101/documents');   // attached to the draft, before any posting
    expect((upload.request.body as FormData).get('file')).toBeInstanceOf(File);
    upload.flush({ id: 9, fileName: 'schedule.pdf', description: null, contentType: 'application/pdf', sizeBytes: 8, replacesDocumentId: null, uploadedBy: 'Test User', uploadedDate: '2026-10-23T08:00:00Z' });
  });

  it('sends encashed units as a deduction and shows the encashment limits', async () => {
    await create();
    await render();
    await chooseThandi(WITHOUT_OPENING);

    const kinds = [...page.querySelectorAll<HTMLOptionElement>('#adjustmentType option')].map((o) => o.textContent?.trim());
    expect(kinds).toEqual(['Adjustment', 'Encashment']);

    selectOption(page, 'adjustmentType', 'Encashment');
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    typeInto(page, 'units', '3');
    typeInto(page, 'effectiveDate', '01/05/2026');
    typeInto(page, 'reason', 'Encash on request');
    await wait(450);
    const check = http.expectOne('/api/leave/adjustments/employees/7/preview');
    expect(check.request.body).toEqual(expect.objectContaining({ adjustmentType: 'Encashment', units: -3, effectiveDate: '2026-05-01' }));
    check.flush(preview({ warnings: ['Adjustments and encashments are saved as drafts.'] }));
    await render();

    expect(page.textContent).toContain('Encash at least 1 day and at most 10 days');
    expect(page.querySelector('.la-target')?.textContent).toContain('-3.00');
    expect(page.textContent).toContain('saved as drafts');
    expect(page.textContent).toContain('Save Draft');
  });

  it('saves and submits a new adjustment in one click', async () => {
    await create();
    await render();
    await chooseThandi(WITHOUT_OPENING);
    selectOption(page, 'leaveTypeId', 'Annual Leave');
    typeInto(page, 'units', '2');
    typeInto(page, 'effectiveDate', '01/05/2026');
    typeInto(page, 'reason', 'Correction');
    await wait(450);
    http.expectOne('/api/leave/adjustments/employees/7/preview').flush(preview());
    await render();

    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes('Submit for Approval'))!.click();
    const actions = { canSubmit: true, canEdit: true, canCancel: true, canCancelApproved: false, processingEnabled: true, notice: null };
    http.expectOne('/api/leave/adjustments').flush(saved({ actions }));
    const submit = http.expectOne('/api/leave/adjustments/101/submit');
    expect(submit.request.body).toEqual({ version: 1 });
    submit.flush(saved({ status: 'Submitted', version: 2 }));
    await render();

    expect(navigate).toHaveBeenCalledWith(['/leave-management/adjustments', 101], { replaceUrl: true, state: undefined });
  });

  it('a deduction is negative and refusals block saving', async () => {
    await create();
    await render();
    await chooseThandi(WITHOUT_OPENING);

    selectOption(page, 'leaveTypeId', 'Annual Leave');
    selectOption(page, 'direction', '− Deduct');
    typeInto(page, 'units', '8');
    typeInto(page, 'effectiveDate', '01/05/2026');
    typeInto(page, 'reason', 'Overpaid');
    await wait(450);
    const check = http.expectOne('/api/leave/adjustments/employees/7/preview');
    expect(check.request.body).toEqual(expect.objectContaining({ adjustmentType: 'Adjustment', units: -8 }));
    check.flush(preview({ canSave: false, newBalance: -2, errors: { units: ['Annual Leave does not allow negative leave.'] } }));
    await render();

    expect(page.textContent).toContain('does not allow negative leave');
    expect(page.querySelector<HTMLButtonElement>('.btn-primary')!.disabled).toBe(true);
  });

  it('an approved opening balance is read-only and its documents can be downloaded but not changed', async () => {
    await create(101);
    http.expectOne('/api/leave/adjustments/101').flush(saved({
      adjustmentType: 'OpeningBalance', status: 'Approved', units: 5,
      actions: { canSubmit: false, canEdit: false, canCancel: false, canCancelApproved: false, processingEnabled: true, notice: null },
    }));
    http.expectOne('/api/leave/adjustments/employees/7/context').flush(WITH_OPENING);
    http.expectOne('/api/leave/adjustments/101/documents').flush([
      { id: 9, fileName: 'Balance.pdf', description: null, contentType: 'application/pdf', sizeBytes: 8, replacesDocumentId: null, uploadedBy: 'Test User', uploadedDate: '2026-10-21T08:00:00Z' },
    ]);
    await render();

    expect(page.querySelector('h1')?.textContent).toContain('Opening Balance LA-101');
    expect(page.querySelector<HTMLSelectElement>('#leaveTypeId')!.disabled).toBe(true);
    expect(page.textContent).not.toContain('Save Changes');
    expect(page.querySelector<HTMLAnchorElement>('.lr-documents a')!.getAttribute('href')).toBe('/api/leave/adjustments/101/documents/9/content');
    expect(page.querySelector('input[type=file]')).toBeNull();
    expect(page.textContent).not.toContain('Replace');
    expect(page.textContent).not.toContain('Delete');
    expect(page.querySelector('.lr-head')?.textContent).not.toContain('Cancel');   // approved adjustments are corrected, never cancelled
  });

  it('a draft opening balance takes documents and is submitted for approval once with its version', async () => {
    const draftActions = { canSubmit: true, canEdit: true, canCancel: true, canCancelApproved: false, processingEnabled: true, notice: null };
    await create(101);
    http.expectOne('/api/leave/adjustments/101').flush(saved({ adjustmentType: 'OpeningBalance', status: 'Draft', units: 5, effectiveDate: '2026-03-01', actions: draftActions }));
    http.expectOne('/api/leave/adjustments/employees/7/context').flush(WITH_OPENING);
    http.expectOne('/api/leave/adjustments/101/documents').flush([]);
    await render();

    expect(page.querySelector('.status-badge')?.textContent).toContain('Draft');
    expect(page.querySelector('input[type=file]')).not.toBeNull();
    const submitButton = [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes('Submit for Approval'))!;
    expect(submitButton).toBeDefined();
    expect(page.textContent).not.toContain('Post Opening Balance');

    vi.spyOn(TestBed.inject(MatDialog), 'open').mockReturnValue({ afterClosed: () => of(true) } as never);
    submitButton.click();
    const submit = http.expectOne('/api/leave/adjustments/101/submit');
    expect(submit.request.body).toEqual({ version: 1 });
    fixture.detectChanges();
    expect(submitButton.disabled).toBe(true);   // no second submission while the first is running
    submit.flush(saved({
      adjustmentType: 'OpeningBalance', status: 'Submitted', units: 5, effectiveDate: '2026-03-01', version: 2,
      actions: { ...draftActions, canSubmit: false, canEdit: false },
    }));
    http.expectOne('/api/leave/adjustments/employees/7/context').flush(WITH_OPENING);
    http.expectOne('/api/leave/adjustments/101/documents').flush([]);
    await render();

    expect(page.textContent).not.toContain('Submit for Approval');
    expect(page.querySelector('input[type=file]')).toBeNull();   // approved at a level: documents locked
  });

  it('a user without Capture Opening Balances cannot submit a draft opening balance', async () => {
    await create(101);
    http.expectOne('/api/leave/adjustments/101').flush(saved({
      adjustmentType: 'OpeningBalance', status: 'Draft', units: 5, effectiveDate: '2026-03-01',
      actions: { canSubmit: true, canEdit: true, canCancel: true, canCancelApproved: false, processingEnabled: true, notice: null },
    }));
    http.expectOne('/api/leave/adjustments/employees/7/context').flush(WITHOUT_OPENING);
    http.expectOne('/api/leave/adjustments/101/documents').flush([]);
    await render();

    expect(page.textContent).not.toContain('Submit for Approval');
  });
});

describe('LeaveAdjustmentListPage', () => {
  it('lists adjustments with their LA document numbers and filters by type', async () => {
    await TestBed.configureTestingModule({ imports: [LeaveAdjustmentListPage], providers: providers() }).compileComponents();
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(LeaveAdjustmentListPage);
    const page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();

    const item = (id: number, adjustmentType: LeaveAdjustmentSummary['adjustmentType'], units: number): LeaveAdjustmentSummary => ({
      id, employeeId: 7, empCode: '0049', employeeName: 'Thandi Mokoena', leaveTypeId: 18, leaveType: 'Annual Leave', leaveTypeColor: null,
      rule: 'Current cycle', adjustmentType, units, balanceUnit: 'Days', effectiveDate: '2026-03-01', status: 'Approved',
      manualDocumentNumber: null, createdDate: '2026-10-21T08:00:00Z',
    });
    http.expectOne('/api/leave/adjustments').flush([item(101, 'OpeningBalance', 12.5), item(102, 'Encashment', -3)]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('LA-101');
    expect(page.textContent).toContain('+12.50');
    expect(page.textContent).toContain('-3.00');

    selectOption(page, 'typeFilter', 'Encashment');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('LA-101');
    http.verify();
  });
});
