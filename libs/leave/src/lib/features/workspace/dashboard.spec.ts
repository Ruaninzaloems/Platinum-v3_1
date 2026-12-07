import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { LeaveDashboardPage } from './dashboard';
import { ForfeitWarning } from './workspace.models';
import { capabilities, dashboard, listItem } from './workspace.testing';

describe('LeaveDashboardPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveDashboardPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveDashboardPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveDashboardPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function load(view: ReturnType<typeof dashboard>, warnings: ForfeitWarning[] = []): Promise<void> {
    http.expectOne('/api/leave/workspace/dashboard').flush(view);
    // Asked for only when the user is an employee.
    http.match('/api/leave/workspace/forfeit-warnings').forEach((request) => request.flush(warnings));
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('warns the employee of leave that will be forfeited soon', async () => {
    await load(dashboard(), [
      { leaveTypeId: 70, leaveType: 'Family Responsibility Leave', balanceUnit: 'Days', units: 2, forfeitDate: '2027-01-01', isExpiry: false },
      { leaveTypeId: 374, leaveType: 'Study Leave', balanceUnit: 'Days', units: 3, forfeitDate: '2027-03-02', isExpiry: true },
    ]);

    const warnings = Array.from(page.querySelectorAll('.ws-banner-warn')).map((w) => w.textContent!.replace(/\s+/g, ' ').trim());
    expect(warnings).toEqual([
      'hourglass_bottom Family Responsibility Leave: 2 days will be forfeited on 01/01/2027 unless taken before then.',
      'hourglass_bottom Study Leave: 3 days carried forward will be forfeited on 02/03/2027 unless taken before then.',
    ]);
  });

  it('gives an ordinary employee their balances and requests, and no approval, team or exception sections', async () => {
    await load(dashboard());

    const text = page.textContent!;
    expect(text).toContain('Rita');
    expect(text).toContain('My leave');
    expect(text).toContain('13 days');
    expect(text).toContain('Awaiting Level 1 recommendation');
    expect(text).toContain('Now with Supervisor (510): Andile Approver');
    expect(text).not.toContain('Awaiting my action');
    expect(text).not.toContain('My team');
    expect(text).not.toContain('Approval exceptions');
    expect(page.querySelector('a[href="/leave-management/my-leave/new"]')).not.toBeNull();
    expect(page.querySelector('.ws-banner-info')?.textContent).toContain('not switched on yet');
  });

  it('adds what awaits an approver, the team for a manager and exceptions when allowed', async () => {
    await load(
      dashboard({
        capabilities: capabilities({ holdsApprovalPosition: true, hasTeam: true, isLeaveSetup: true }),
        awaitingMyActionCount: 1,
        awaitingMyAction: [listItem({ employee: { employeeId: 2, empCode: 'E002', name: 'Thabo Team' } })],
        teamSize: 4,
        teamPendingCount: 1,
        teamUpcoming: [listItem({ employee: { employeeId: 3, empCode: null, name: 'Zanele Report' }, status: 'Approved' })],
        exceptionCount: 2,
      }),
    );

    const text = page.textContent!;
    expect(text).toContain('Awaiting my action');
    expect(text).toContain('Thabo Team');
    expect(text).toContain('In my team · 1 pending');
    expect(text).toContain('Zanele Report');
    expect(text).toContain('Approval exceptions');
  });

  it('explains when the user is not an employee', async () => {
    await load(dashboard({ me: null, myPosition: null, capabilities: capabilities({ isEmployee: false, canRequestLeave: false }), balances: [], myOpen: [] }));

    expect(page.textContent).toContain('not linked to an employee');
    expect(page.textContent).not.toContain('My balances');
  });
});
