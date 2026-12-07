import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNativeDateAdapter } from '@angular/material/core';

import { LeaveRegisterPage } from './leave-register';
import { LeaveRegisterFilters, LeaveRegisterReport, RegisterTotals } from './leave-register.models';

const FILTERS: LeaveRegisterFilters = {
  departments: [{ id: 10, name: 'Finance', code: null, departmentId: null, enabled: true }],
  divisions: [{ id: 20, name: 'Payroll', code: null, departmentId: 10, enabled: true }],
  cycles: [{ id: 1, name: 'Permanent' }],
  leaveSchemes: [{ id: 3, name: 'Permanent Employees 24' }],
  leaveTypes: [{ id: 5, name: 'Annual Leave' }],
  organisationName: 'Mnquma Municipality',
};

function totals(broughtForward: number, closing: number, taken = 0, accrued = 0): RegisterTotals {
  return { broughtForward, openingLoaded: 0, accrued, taken, adjusted: 0, carriedForward: 0, forfeited: 0, encashed: 0, closing };
}

const REPORT: LeaveRegisterReport = {
  from: '2026-12-01',
  to: '2026-12-31',
  organisationName: 'Mnquma Municipality',
  generatedAt: '2026-11-10T09:00:00',
  criteria: [{ label: 'From Date', value: '01/12/2026' }],
  employeesInScope: 3,
  employeesWithoutLeave: 2,
  summary: [{ leaveTypeId: 5, description: 'Annual Leave', unit: 'days', employees: 1, totals: totals(20, 18.67, -9, 1.67) }],
  employees: [
    {
      employee: {
        id: 7,
        empCode: '0002',
        name: 'Nontutuzelo Tinzi',
        joiningDate: '1993-05-02',
        endDate: null,
        department: 'Finance',
        division: null,
        cycle: 'Permanent',
        leaveScheme: 'Permanent Employees 24',
      },
      leaveTypes: [
        {
          leaveTypeId: 5,
          description: 'Annual Leave',
          unit: 'days',
          totals: totals(20, 12.67, -9, 1.67),
          rules: [
            {
              ruleId: 11,
              deductionPriority: 1,
              description: 'Annual 24 days',
              totals: totals(20, 12.67, -9, 1.67),
              lines: [
                {
                  kind: 'taken',
                  description: 'Taken',
                  startDate: '2026-12-21',
                  endDate: '2026-12-31',
                  documentNumber: 'LR-50',
                  details: 'Family',
                  captureDate: '2026-12-01',
                  units: -9,
                  balance: 11,
                },
                {
                  kind: 'accrued',
                  description: 'Accrued',
                  startDate: '2026-12-31',
                  endDate: '2026-12-31',
                  documentNumber: null,
                  details: 'Payroll accrual',
                  captureDate: '2026-12-31',
                  units: 1.6667,
                  balance: 12.6667,
                },
              ],
            },
          ],
        },
      ],
    },
  ],
};

describe('LeaveRegisterPage', () => {
  let fixture: ComponentFixture<LeaveRegisterPage>;
  let http: HttpTestingController;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeaveRegisterPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideNativeDateAdapter()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveRegisterPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/reports/leave-register/filters').flush(FILTERS);
    await fixture.whenStable();
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label))!;
  }

  function select(id: string, index: number): void {
    const element = page.querySelector<HTMLSelectElement>(id)!;
    element.selectedIndex = index;
    element.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  }

  it('runs the register with the chosen filters and shows each employee with lines and balances', async () => {
    expect(button('Print').disabled).toBe(true);
    select('#lrDepartment', 1);
    select('#lrType', 1);

    button('View register').click();
    const request = http.expectOne((r) => r.url === '/api/leave/reports/leave-register');
    expect(request.request.params.get('departmentId')).toBe('10');
    expect(request.request.params.get('leaveTypeId')).toBe('5');
    expect(request.request.params.has('cycleId')).toBe(false);
    expect(request.request.params.get('from')).toMatch(/^\d{4}-\d{2}-01$/);
    request.flush(REPORT);
    await fixture.whenStable();
    fixture.detectChanges();

    const text = page.textContent ?? '';
    expect(text).toContain('0002');
    expect(text).toContain('Nontutuzelo Tinzi');
    expect(text).toContain('Balance brought forward');
    expect(text).toContain('LR-50');
    expect(text).toContain('21/12/2026');
    expect(text).toContain('-9.00');
    expect(text).toContain('12.67');
    expect(text).toContain('2 without leave balances or movements left out');
    expect(text).not.toContain('Deduction priority 1');
    expect(button('Print').disabled).toBe(false);
  });

  it('downloads the register as Excel', () => {
    const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:x');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);

    button('Export to Excel').click();
    http
      .expectOne((r) => r.url === '/api/leave/reports/leave-register/export')
      .flush(new Blob(['x']), { headers: { 'Content-Disposition': 'attachment; filename=leave-register.xlsx' } });

    expect(create).toHaveBeenCalled();
  });

  it('refuses a To Date before the From Date without calling the API', () => {
    page.querySelector<HTMLInputElement>('#lrTo')!.value = '01/01/2020';
    page.querySelector<HTMLInputElement>('#lrTo')!.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    button('View register').click();
    fixture.detectChanges();

    const popup = document.querySelector('app-message-dialog')!;
    expect(popup.textContent).toContain('Register not produced');
    expect(popup.textContent).toContain('To Date must be on or after');
    expect(page.querySelector('.form-banner-error')).toBeNull();
  });
});
