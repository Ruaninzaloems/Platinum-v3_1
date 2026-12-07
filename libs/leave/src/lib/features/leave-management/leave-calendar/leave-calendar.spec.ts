import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { Router, provideRouter } from '@angular/router';

import { AuthService } from '../../../core/auth/auth.service';
import { CalendarLeave } from '../my-calendar/my-calendar.models';
import { LeaveCalendarPage } from './leave-calendar';
import { CalendarFilters, LeaveRoster, RosterEmployee } from './leave-calendar.models';

const FILTERS: CalendarFilters = {
  departments: [
    { id: 5, name: 'Technical Services', code: '0005', departmentId: null, enabled: true },
    { id: 6, name: 'Financial Services', code: '0006', departmentId: null, enabled: true },
  ],
  divisions: [
    { id: 51, name: 'Electrical', code: null, departmentId: 5, enabled: true },
    { id: 61, name: 'Budget', code: null, departmentId: 6, enabled: true },
  ],
  leaveTypes: [{ id: 18, description: 'Annual Leave', color: '#3CB371' }],
};

function leave(employeeId: number, date: string, requestId = 101, portion = 1): CalendarLeave {
  return { employeeId, date, leaveRequestId: requestId, status: 'Approved', leaveTypeId: 18, leaveType: 'Annual Leave', leaveTypeColor: '#3CB371', balanceUnit: 'Days', portion, chargedUnits: portion, exclusion: 'None' } as CalendarLeave;
}

function employee(id: number, name: string, days: CalendarLeave[]): RosterEmployee {
  return {
    employee: { id, empCode: `EMP${id}`, name, departmentId: 5, department: 'Technical Services', divisionId: 51, division: 'Electrical' },
    offDates: ['2026-10-03', '2026-10-04'],
    leave: days,
    scheduleError: null,
  };
}

function roster(from: string, to: string, employees: RosterEmployee[]): LeaveRoster {
  return {
    from,
    to,
    holidays: [],
    employees,
    summary: { onLeaveToday: 1, requestsInView: 2, employeesInView: employees.length, employeesOnLeaveInView: employees.length, busiestDay: '2026-10-21', busiestDayCount: 2 },
  };
}

describe('LeaveCalendarPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveCalendarPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 9, 21, 9, 0));
    await TestBed.configureTestingModule({
      imports: [LeaveCalendarPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  async function open(permissions: number[]): Promise<void> {
    TestBed.inject(AuthService).permissions.set(new Set(permissions));
    fixture = TestBed.createComponent(LeaveCalendarPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/calendar/filters').flush(FILTERS);
  }

  function rosterRequest(): TestRequest {
    return http.expectOne((r) => r.url === '/api/leave/calendar');
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('shows the month as a roster with leave, off days and the people-on-leave row', async () => {
    await open([3308]);
    const request = rosterRequest();
    expect(request.request.params.get('from')).toBe('2026-10-01');
    expect(request.request.params.get('to')).toBe('2026-10-31');
    expect(request.request.params.get('onlyWithLeave')).toBe('true');
    request.flush(roster('2026-10-01', '2026-10-31', [
      employee(1, 'Botha, Jayden', [leave(1, '2026-10-21'), leave(1, '2026-10-22', 101, 0.5)]),
      employee(2, 'Naidoo, Priya', [leave(2, '2026-10-21', 102)]),
    ]));
    await render();

    expect(page.querySelectorAll('.lc-roster thead th').length).toBe(32);   // employee + 31 days
    expect(page.querySelectorAll('.lc-roster tbody tr').length).toBe(2);
    expect(page.querySelectorAll('.lc-bar-leave').length).toBe(3);
    expect(page.querySelectorAll('.lc-bar-leave.half').length).toBe(1);
    expect(page.querySelector('.lc-roster tbody tr td.off')).not.toBeNull();
    const footer = Array.from(page.querySelectorAll('.lc-roster tfoot td')).map((td) => td.textContent?.trim());
    expect(footer[20]).toBe('2');   // 21 October
    expect(page.querySelector('.lc-kpis')?.textContent).toContain('21/10/2026');
  });

  it('reloads with the department, division and leave type chosen', async () => {
    await open([3308]);
    rosterRequest().flush(roster('2026-10-01', '2026-10-31', []));
    await render();

    const [department, division, type] = Array.from(page.querySelectorAll<HTMLSelectElement>('.lc-bar select'));
    department.value = department.options[1].value;   // Technical Services (options are sorted as given)
    department.dispatchEvent(new Event('change'));
    await render();
    const byDepartment = rosterRequest();
    expect(byDepartment.request.params.get('departmentId')).toBe('5');
    byDepartment.flush(roster('2026-10-01', '2026-10-31', []));
    await render();

    expect(Array.from(division.options).map((o) => o.text.trim())).toEqual(['All Divisions', 'Electrical']);
    type.value = type.options[1].value;
    type.dispatchEvent(new Event('change'));
    expect(rosterRequest().request.params.get('leaveTypeId')).toBe('18');
  });

  it('shows the month grid with up to four names a day and opens requests only for HR capturers', async () => {
    await open([3308]);
    rosterRequest().flush(roster('2026-10-01', '2026-10-31', []));
    await render();

    Array.from(page.querySelectorAll<HTMLButtonElement>('.lc-toggle button')).find((b) => b.textContent?.includes('Month'))!.click();
    const month = rosterRequest();
    expect(month.request.params.get('from')).toBe('2026-09-28');
    expect(month.request.params.get('to')).toBe('2026-11-01');
    month.flush(roster('2026-09-28', '2026-11-01', [1, 2, 3, 4, 5].map((id) => employee(id, `Employee ${id}`, [leave(id, '2026-10-21', 100 + id)]))));
    await render();

    expect(page.querySelectorAll('.lc-chip').length).toBe(4);
    expect(page.querySelector('.lc-more')?.textContent).toContain('+1 more');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    page.querySelector<HTMLElement>('.lc-chip')!.click();
    expect(navigate).not.toHaveBeenCalled();   // no Capture Leave (HR) permission
  });

  it('opens the request in Capture Leave (HR) when the user may', async () => {
    await open([3308, 3305]);
    rosterRequest().flush(roster('2026-10-01', '2026-10-31', [employee(1, 'Botha, Jayden', [leave(1, '2026-10-21')])]));
    await render();

    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    page.querySelector<HTMLElement>('.lc-bar-leave')!.click();

    expect(navigate).toHaveBeenCalledWith(['/leave-management/capture', 101]);
  });
});
