import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatSnackBar } from '@angular/material/snack-bar';
import { provideRouter } from '@angular/router';

import { approvalOverview } from '../approval-workflows/approval-workflows.testing';
import { LeaveSetup, MasterApproverPosition } from '../setup/leave-setup.service';
import { ApprovalSetupPage } from './approval-setup';

const POSITIONS: MasterApproverPosition[] = [
  {
    positionId: 541,
    code: 'CFO',
    description: 'Chief Financial Officer (541)',
    isActive: true,
    holderEmployeeId: 7,
    holderName: 'Cornelius du Plessis',
    holderIsActing: false,
    isVacant: false,
  },
  {
    positionId: 681,
    code: 'MM',
    description: 'Municipal Manager (681)',
    isActive: true,
    holderEmployeeId: null,
    holderName: null,
    holderIsActing: false,
    isVacant: true,
  },
];

const SAVED: LeaveSetup = {
  isConfigured: true,
  enableLeave: true,
  leaveStartDate: '2026-03-01',
  sendEmailNotifications: true,
  sendSmsNotifications: false,
  approvalReminderAfterDays: 2,
  approvalReminderRepeatDays: 3,
  escalationDurationDays: 5,
  notificationForfeitLeaveDays: 30,
  priorFinancialYearProcessingMonths: 1,
  // Kept as saved: the Master Approver save must not switch Leave permission maintenance off.
  allowPermissionMaintenance: true,
  masterApproverPositionId: null,
  masterApprover: null,
  createdBy: 12,
  createdByName: 'Thandi Mokoena',
  createdDate: '2026-10-08T09:00:00Z',
  modifiedBy: null,
  modifiedByName: null,
  modifiedDate: null,
};

describe('ApprovalSetupPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApprovalSetupPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ApprovalSetupPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatSnackBar, useValue: { open: vi.fn() } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ApprovalSetupPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    // The Approval Methods card loads the approval configuration.
    http.match('/api/leave/approval-workflows').forEach((request) => request.flush(approvalOverview()));
    http.verify();
  });

  async function load(setup: LeaveSetup): Promise<void> {
    http.expectOne('/api/leave/setup/positions').flush(POSITIONS);
    http.expectOne('/api/leave/setup').flush(setup);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function type(id: string, value: string): void {
    const element = page.querySelector<HTMLInputElement>(`#${id}`)!;
    element.value = value;
    element.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function saveButton(): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes('Save Master Approver'))!;
  }

  it('shows the Master Approver and the approval methods', async () => {
    await load(SAVED);
    http.expectOne('/api/leave/approval-workflows').flush(approvalOverview());
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Leave Master Approver');
    expect(page.querySelectorAll('app-approval-methods tbody tr')).toHaveLength(5);
    expect(saveButton().disabled).toBe(true);
  });

  it('saves the picked position with the saved Leave Setup values unchanged', async () => {
    await load(SAVED);

    type('masterApproverSearch', 'financial');
    page.querySelector<HTMLButtonElement>('button[role="option"]')!.click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Held today by Cornelius du Plessis.');

    saveButton().click();
    const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
    expect(request.request.body).toEqual({
      enableLeave: true,
      leaveStartDate: '2026-03-01',
      sendEmailNotifications: true,
      sendSmsNotifications: false,
      approvalReminderAfterDays: 2,
      approvalReminderRepeatDays: 3,
      escalationDurationDays: 5,
      notificationForfeitLeaveDays: 30,
      priorFinancialYearProcessingMonths: 1,
      allowPermissionMaintenance: true,
      masterApproverPositionId: 541,
    });
    request.flush({ ...SAVED, masterApproverPositionId: 541, masterApprover: POSITIONS[0] });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(saveButton().disabled).toBe(true);
  });

  it('warns when the chosen position is vacant and can be cleared', async () => {
    await load({ ...SAVED, masterApproverPositionId: 681, masterApprover: POSITIONS[1] });

    expect(page.textContent).toContain('nobody holds the authority now');

    page.querySelector<HTMLButtonElement>('button[aria-label="Clear Municipal Manager (681)"]')!.click();
    fixture.detectChanges();
    saveButton().click();
    const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
    expect(request.request.body.masterApproverPositionId).toBeNull();
    request.flush(SAVED);
  });

  it('shows the API message for an invalid position on the field', async () => {
    await load(SAVED);

    type('masterApproverSearch', 'municipal');
    page.querySelector<HTMLButtonElement>('button[role="option"]')!.click();
    fixture.detectChanges();
    saveButton().click();
    http.expectOne({ method: 'PUT', url: '/api/leave/setup' }).flush(
      { errors: { masterApproverPositionId: ['Old post is disabled or obsolete; choose another Master Approver position.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();

    expect(page.querySelector('.form-error')?.textContent).toContain('choose another Master Approver position');
  });

  it('lists the recorded changes on request', async () => {
    await load(SAVED);

    page.querySelector<HTMLButtonElement>('.history-toggle')!.click();
    http.expectOne('/api/leave/setup/master-approver/history').flush([
      {
        id: 1,
        previousPositionId: null,
        previousPosition: null,
        positionId: 541,
        position: 'Chief Financial Officer (541)',
        changedBy: 12,
        changedByName: 'Thandi Mokoena',
        changedDate: '2026-10-08T09:00:00Z',
      },
    ]);
    fixture.detectChanges();

    expect(page.querySelector('.master-history')?.textContent).toContain(
      'Thandi Mokoena: none → Chief Financial Officer (541)',
    );
  });

  it('asks for the Leave Setup to be saved first and cannot save until then', async () => {
    await load({ ...SAVED, isConfigured: false });

    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Save the Leave Setup first');
    expect(page.querySelector<HTMLInputElement>('#masterApproverSearch')!.disabled).toBe(true);
    expect(saveButton().disabled).toBe(true);
  });
});
