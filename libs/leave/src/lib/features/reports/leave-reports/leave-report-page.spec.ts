import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNativeDateAdapter } from '@angular/material/core';
import { ActivatedRoute } from '@angular/router';

import { LeaveRegisterFilters } from '../leave-register/leave-register.models';
import { LeaveReportPage } from './leave-report-page';
import { LeaveReport } from './leave-reports.models';

const FILTERS: LeaveRegisterFilters = {
  departments: [{ id: 10, name: 'Finance', code: null, departmentId: null, enabled: true }],
  divisions: [],
  cycles: [],
  leaveSchemes: [],
  leaveTypes: [{ id: 5, name: 'Annual Leave' }],
  organisationName: 'Mnquma Municipality',
};

const STATUS_REPORT: LeaveReport = {
  key: 'transaction-status',
  title: 'Leave Transaction Status',
  organisationName: 'Mnquma Municipality',
  generatedAt: '2026-11-24T09:00:00',
  criteria: [{ label: 'From', value: '01/11/2026' }],
  notes: ['Drafts are not listed.'],
  columns: [
    { key: 'employeeNumber', label: 'Employee Number', type: 'text', width: 2 },
    { key: 'documentNumber', label: 'Document Number', type: 'text', width: 2 },
    { key: 'startDate', label: 'Start Date', type: 'date', width: 2 },
    { key: 'days', label: 'Days', type: 'number', width: 1 },
    { key: 'firstApprover', label: 'First Approver', type: 'text', width: 4 },
  ],
  rows: [
    { employeeNumber: '0002', documentNumber: 'LR-41', startDate: '2026-11-23', days: 2, firstApprover: 'Supervisor Electrical (Pending)' },
    { employeeNumber: '0010', documentNumber: 'LA-7', startDate: '2026-11-02', days: -1.5, firstApprover: null },
  ],
  totalsLabel: null,
  totals: [],
};

describe('LeaveReportPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeaveReportPage>;
  let page: HTMLElement;

  async function open(report: string): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [LeaveReportPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNativeDateAdapter(),
        { provide: ActivatedRoute, useValue: { snapshot: { data: { report } } } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeaveReportPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/reports/filters').flush(FILTERS);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  afterEach(() => http.verify());

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label))!;
  }

  it('runs the transaction status report with its status filter and shows the columns the API returns', async () => {
    await open('transaction-status');
    expect(page.querySelector('.page-title')?.textContent).toContain('Leave Transaction Status');
    const status = page.querySelector<HTMLSelectElement>('#rpStatus')!;
    status.selectedIndex = 1;
    status.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    button('View report').click();
    const request = http.expectOne((r) => r.url === '/api/leave/reports/transaction-status');
    expect(request.request.params.get('status')).toBe('pending');
    expect(request.request.params.get('from')).toMatch(/^\d{4}-\d{2}-01$/);
    request.flush(STATUS_REPORT);
    await fixture.whenStable();
    fixture.detectChanges();

    const headers = [...page.querySelectorAll('.rp-table th')].map((th) => th.textContent?.trim());
    expect(headers).toEqual(['Employee Number', 'Document Number', 'Start Date', 'Days', 'First Approver']);
    const rows = [...page.querySelectorAll('.rp-table tbody tr')].map((tr) => tr.textContent ?? '');
    expect(rows[0]).toContain('23/11/2026');
    expect(rows[0]).toContain('Supervisor Electrical (Pending)');
    expect(rows[1]).toContain('-1.50');
    expect(page.querySelector('.negative')?.textContent).toContain('-1.50');
    expect(page.textContent).toContain('2 rows');
  });

  it('asks the balance report for one as-at date and no status', async () => {
    await open('leave-balance');
    expect(page.querySelector('#rpFrom')).toBeNull();
    expect(page.querySelector('#rpStatus')).toBeNull();
    expect(page.querySelector('label[for="rpTo"]')?.textContent).toContain('As at Date');

    button('View report').click();
    const request = http.expectOne((r) => r.url === '/api/leave/reports/leave-balance');
    expect(request.request.params.has('from')).toBe(false);
    expect(request.request.params.get('to')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    request.flush({ ...STATUS_REPORT, key: 'leave-balance', rows: [], totals: [] });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('Nothing to report for these filters');
  });

  it('downloads the report as Excel', async () => {
    await open('leave-taken');
    const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:x');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);

    button('Export to Excel').click();
    http
      .expectOne((r) => r.url === '/api/leave/reports/leave-taken/export')
      .flush(new Blob(['x']), { headers: { 'Content-Disposition': 'attachment; filename=leave-taken.xlsx' } });

    expect(create).toHaveBeenCalled();
  });
});
