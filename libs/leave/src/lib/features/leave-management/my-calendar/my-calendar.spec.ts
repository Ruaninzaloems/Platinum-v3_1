import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { Router, provideRouter } from '@angular/router';

import { CaptureContext } from '../leave-requests/leave-requests.models';
import { CalendarDay, EmployeeCalendar } from './my-calendar.models';
import { MyCalendarPage } from './my-calendar';

const CONTEXT: CaptureContext = {
  employee: { id: 7, empCode: '0049', fullName: 'Thandi Mokoena', joiningDate: '2015-03-02', endDate: null, shift: null, shiftRotation: 'Normal Hours' },
  v2ProcessingActive: true,
  leaveStartDate: '2026-03-01',
  notices: [],
  leaveTypes: [
    {
      id: 18, description: 'Annual Leave', leaveBaseType: 'WorkingDays', includePublicHolidays: false, balanceUnit: 'Days',
      allowNegativeBalance: false, negativeBalanceLimit: null, documentRequired: false, allowEncashment: false, minEncashment: null, maxEncashment: null, entitlement: [], reasons: [],
      balances: [
        {
          leaveTypeRuleId: 17, deductionPriority: 1, description: 'Accumulative', ruleStartDate: '2026-03-01', ruleEndDate: '9999-12-31',
          opening: 24, accrued: 0, carriedForward: 0, adjusted: 0, taken: -3, forfeited: 0, encashed: 0, pending: 2, balance: 21, available: 19,
        },
      ],
    },
  ],
};

/** Monday 28 Sep – Sunday 1 Nov 2026 (the weeks around October), Mon–Fri NWH, weekends off. */
function october(): EmployeeCalendar {
  const days: CalendarDay[] = [];
  for (let d = new Date(2026, 8, 28); d <= new Date(2026, 10, 1); d = new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1)) {
    const iso = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    const working = d.getDay() !== 0 && d.getDay() !== 6;
    days.push({
      date: iso,
      shift: working
        ? { shiftId: 1, name: 'Normal Working Hours', shortName: 'NWH', startTime: '07:30:00', endTime: '16:15:00', hours: 8, isWorkingDay: true }
        : { shiftId: 5, name: 'Day Off', shortName: 'OFF', startTime: null, endTime: null, hours: 0, isWorkingDay: false },
      publicHoliday: null,
      leave: iso === '2026-10-22'
        ? [{ date: iso, leaveRequestId: 101, status: 'Submitted', leaveTypeId: 18, leaveType: 'Annual Leave', leaveTypeColor: '#3CB371', balanceUnit: 'Days', portion: 0.5, chargedUnits: 0.5, exclusion: 'None' }]
        : [],
    });
  }
  return { employeeId: 7, from: '2026-09-28', to: '2026-11-01', scheduleError: null, days };
}

describe('MyCalendarPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<MyCalendarPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 9, 21, 9, 0));
    await TestBed.configureTestingModule({
      imports: [MyCalendarPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(MyCalendarPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  async function flushMonth(): Promise<void> {
    http.expectOne((r) => r.url === '/api/leave/self-service/calendar' && r.params.get('from') === '2026-09-28' && r.params.get('to') === '2026-11-01').flush(october());
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    http.expectOne('/api/leave/self-service/requests').flush([
      { id: 101, employeeId: 7, empCode: '0049', employeeName: 'Thandi Mokoena', leaveTypeId: 18, leaveType: 'Annual Leave', leaveTypeColor: '#3CB371',
        source: 'SelfService', status: 'Submitted', startDate: '2026-10-22', endDate: '2026-10-22', totalUnits: 0.5, balanceUnit: 'Days',
        manualDocumentNumber: null, createdBy: 17, createdDate: '2026-10-20T08:00:00Z' },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('shows the month in whole weeks with shifts, off days, leave and balances', async () => {
    await flushMonth();

    expect(page.querySelector('.cal-bar h2')?.textContent).toContain('October 2026');
    const cells = page.querySelectorAll('.cal-cell');
    expect(cells.length).toBe(35);
    expect(cells[0].textContent).toContain('NWH 07:30–16:15');   // Monday 28 Sep
    expect(cells[5].classList).toContain('off');                 // Saturday 3 Oct
    const leave = page.querySelector<HTMLElement>('.cal-leave')!;
    expect(leave.textContent).toContain('Annual Leave');
    expect(leave.classList).toContain('pending');
    expect(leave.classList).toContain('half');
    expect(page.querySelector('.cal-today, .cal-cell.today')?.textContent).toContain('21');
    expect(page.querySelector('.cal-side')?.textContent).toContain('19 days');
    expect(page.querySelector('.cal-side')?.textContent).toContain('2 days awaiting approval');
  });

  it('requests leave for the two days clicked', async () => {
    await flushMonth();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const cells = page.querySelectorAll<HTMLButtonElement>('.cal-cell');

    cells[17].click();   // Thursday 15 Oct
    cells[15].click();   // Tuesday 13 Oct (order does not matter)
    fixture.detectChanges();
    expect(page.querySelector('.cal-selection')?.textContent).toContain('13/10/2026');
    expect(page.querySelector('.cal-selection')?.textContent).toContain('3 calendar days');

    Array.from(page.querySelectorAll<HTMLButtonElement>('.cal-side button')).find((b) => b.textContent?.includes('Request leave'))!.click();
    expect(navigate).toHaveBeenCalledWith(['/leave-management/my-leave/new'], { queryParams: { from: '2026-10-13', to: '2026-10-15' } });
  });

  it('loads the whole year for the year view', async () => {
    await flushMonth();

    Array.from(page.querySelectorAll<HTMLButtonElement>('.cal-toggle button')).find((b) => b.textContent?.includes('Year'))!.click();
    http.expectOne((r) => r.url === '/api/leave/self-service/calendar' && r.params.get('from') === '2026-01-01' && r.params.get('to') === '2026-12-31').flush({ ...october(), from: '2026-01-01', to: '2026-12-31' });
    http.expectOne('/api/leave/self-service/context').flush(CONTEXT);
    http.expectOne('/api/leave/self-service/requests').flush([]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelectorAll('.cal-year tbody tr').length).toBe(12);
    expect(page.querySelectorAll('.cal-year .yr-leave').length).toBe(1);
  });
});
