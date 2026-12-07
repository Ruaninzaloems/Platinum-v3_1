import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, provideNativeDateAdapter } from '@angular/material/core';
import { provideRouter } from '@angular/router';

import { DayFirstDateAdapter } from '../../../core/dates';
import { LeaveSetupPage } from './leave-setup';
import { LeaveSetup } from './leave-setup.service';

const SAVED: LeaveSetup = {
  isConfigured: true,
  enableLeave: true,
  leaveStartDate: '2026-03-01',
  sendEmailNotifications: true,
  sendSmsNotifications: false,
  approvalReminderAfterDays: 2,
  approvalReminderRepeatDays: 7,
  escalationDurationDays: 5,
  notificationForfeitLeaveDays: 30,
  priorFinancialYearProcessingMonths: 1,
  allowPermissionMaintenance: false,
  masterApproverPositionId: null,
  masterApprover: null,
  createdBy: 12,
  createdByName: 'Thandi Mokoena',
  createdDate: '2026-10-08T09:00:00Z',
  modifiedBy: null,
  modifiedByName: null,
  modifiedDate: null,
};

describe('LeaveSetupPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveSetupPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveSetupPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveSetupPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    // A successful save re-reads the session, so the Permissions tab follows the Leave Permissions setting.
    http.match('/api/auth/session').forEach((request) =>
      request.flush({ authenticated: true, user: { userId: 1 }, permissions: [] }),
    );
    http.verify();
  });

  async function load(setup: LeaveSetup): Promise<void> {
    http.expectOne('/api/leave/setup').flush(setup);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function input(id: string): HTMLInputElement {
    return page.querySelector<HTMLInputElement>(`#${id}`)!;
  }

  function type(id: string, value: string): void {
    const element = input(id);
    element.value = value;
    element.dispatchEvent(new Event('input'));
    element.dispatchEvent(new Event('blur'));
    fixture.detectChanges();
  }

  function saveButton(): HTMLButtonElement {
    return page.querySelector<HTMLButtonElement>('button[type="submit"]')!;
  }

  it('shows the saved setup with dates as dd/mm/yyyy', async () => {
    await load(SAVED);

    expect(input('leaveStartDate').value).toBe('01/03/2026');
    expect(input('approvalReminderAfterDays').value).toBe('2');
    expect(
      page.querySelector<HTMLSelectElement>('#priorFinancialYearProcessingMonths')!
        .selectedOptions[0].text,
    ).toBe('1 Month');
    expect(page.textContent).toContain('Configured');
    expect(saveButton().disabled).toBe(true);
  });

  it('requires a start date when leave is enabled and does not save', async () => {
    await load(SAVED);

    type('leaveStartDate', '');
    saveButton().click();
    fixture.detectChanges();

    expect(page.textContent).toContain('Leave Start Date is required when leave is enabled.');
    http.expectNone('/api/leave/setup');
  });

  it('saves the form with the start date parsed day-first', async () => {
    await load(SAVED);

    type('leaveStartDate', '15/04/2026');
    type('notificationForfeitLeaveDays', '');
    saveButton().click();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
    expect(request.request.body).toEqual({
      enableLeave: true,
      leaveStartDate: '2026-04-15',
      sendEmailNotifications: true,
      sendSmsNotifications: false,
      approvalReminderAfterDays: 2,
      approvalReminderRepeatDays: 7,
      escalationDurationDays: 5,
      notificationForfeitLeaveDays: null,
      priorFinancialYearProcessingMonths: 1,
      allowPermissionMaintenance: false,
      masterApproverPositionId: null,
    });
    request.flush({ ...SAVED, leaveStartDate: '2026-04-15', notificationForfeitLeaveDays: null });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(saveButton().disabled).toBe(true);
  });

  it('shows API validation messages on the matching field', async () => {
    await load(SAVED);

    type('escalationDurationDays', '7');
    saveButton().click();
    http.expectOne({ method: 'PUT', url: '/api/leave/setup' }).flush(
      {
        errors: {
          escalationDurationDays: ['Escalation Duration must be between 0 and 999 days.'],
        },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();

    expect(page.querySelector('.form-error')?.textContent).toContain(
      'Escalation Duration must be between 0 and 999 days.',
    );
  });

  it('rejects day values outside 0 to 999', async () => {
    await load(SAVED);

    type('approvalReminderAfterDays', '1000');
    saveButton().click();
    fixture.detectChanges();

    expect(page.textContent).toContain(
      'Approval Reminder After must be a whole number between 0 and 999 days.',
    );
    http.expectNone('/api/leave/setup');
  });

  describe('Approval Reminder After (Days)', () => {
    it('is labelled per V3 and optional', async () => {
      await load(SAVED);

      const label = page.querySelector('label[for="approvalReminderAfterDays"]')!;
      expect(label.textContent?.trim()).toBe('Approval Reminder After (Days)');
      expect(label.querySelector('.required')).toBeNull();
    });

    it('rejects negative values and does not save', async () => {
      await load(SAVED);

      type('approvalReminderAfterDays', '-1');
      saveButton().click();
      fixture.detectChanges();

      expect(page.textContent).toContain(
        'Approval Reminder After must be a whole number between 0 and 999 days.',
      );
      http.expectNone('/api/leave/setup');
    });

    it('saves a blank value as null', async () => {
      await load(SAVED);

      type('approvalReminderAfterDays', '');
      saveButton().click();

      const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
      expect(request.request.body.approvalReminderAfterDays).toBeNull();
      request.flush({ ...SAVED, approvalReminderAfterDays: null });
    });
  });

  describe('Reminder Interval (Days)', () => {
    it('is labelled per V3, optional and shows the saved value', async () => {
      await load(SAVED);

      const label = page.querySelector('label[for="approvalReminderRepeatDays"]')!;
      expect(label.textContent?.trim()).toBe('Reminder Interval (Days)');
      expect(label.querySelector('.required')).toBeNull();
      expect(input('approvalReminderRepeatDays').value).toBe('7');
    });

    it('rejects values above 999 and does not save', async () => {
      await load(SAVED);

      type('approvalReminderRepeatDays', '1000');
      saveButton().click();
      fixture.detectChanges();

      expect(page.textContent).toContain(
        'Reminder Interval must be a whole number between 0 and 999 days.',
      );
      http.expectNone('/api/leave/setup');
    });

    it('saves a blank value as null (a single reminder)', async () => {
      await load(SAVED);

      type('approvalReminderRepeatDays', '');
      saveButton().click();

      const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
      expect(request.request.body.approvalReminderRepeatDays).toBeNull();
      request.flush({ ...SAVED, approvalReminderRepeatDays: null });
    });
  });

  it('keeps the saved Master Approver, which is chosen under Leave Approvals', async () => {
    await load({ ...SAVED, masterApproverPositionId: 541 });

    // Not chosen here (the escalation hint may still mention it).
    expect(page.querySelector('[id*="masterApprover"], [formcontrolname*="masterApprover"]')).toBeNull();
    type('escalationDurationDays', '6');
    saveButton().click();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
    expect(request.request.body.masterApproverPositionId).toBe(541);
    request.flush({ ...SAVED, escalationDurationDays: 6, masterApproverPositionId: 541 });
  });

  it('switches on Leave permission maintenance and refreshes the session', async () => {
    await load(SAVED);

    page.querySelector<HTMLButtonElement>('mat-slide-toggle[formcontrolname="allowPermissionMaintenance"] button')!.click();
    fixture.detectChanges();
    saveButton().click();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/setup' });
    expect(request.request.body.allowPermissionMaintenance).toBe(true);
    request.flush({ ...SAVED, allowPermissionMaintenance: true });
    await fixture.whenStable();

    http.expectOne('/api/auth/session').flush({ authenticated: true, user: { userId: 1 }, permissions: [3300, 3312] });
  });

  describe('audit footer', () => {
    it('shows the name of the user who last saved the setup', async () => {
      await load({
        ...SAVED,
        modifiedBy: 15,
        modifiedByName: 'Sipho Dlamini',
        modifiedDate: '2026-10-08T10:15:00Z',
      });

      expect(page.querySelector('.audit-meta')?.textContent).toContain(
        'Last updated by Sipho Dlamini',
      );
    });

    it('falls back to the user ID when the user name is unknown', async () => {
      await load({ ...SAVED, createdByName: null });

      expect(page.querySelector('.audit-meta')?.textContent).toContain('Created by user 12');
    });
  });
});
