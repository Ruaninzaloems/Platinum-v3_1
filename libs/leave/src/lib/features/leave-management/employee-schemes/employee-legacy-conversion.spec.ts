import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { EmployeeLegacyConversionPage } from './employee-legacy-conversion';
import { LegacyAssignmentPreview, LegacyAssignmentRow } from './employee-schemes.models';

const URL = '/api/leave/employee-schemes/legacy-conversion';

function row(id: number, name: string, overrides: Partial<LegacyAssignmentRow> = {}): LegacyAssignmentRow {
  return {
    employeeId: id,
    employeeNumber: String(id).padStart(8, '0'),
    fullName: name,
    conditionOfService: 'SALGBC – Bargaining Council Agreement',
    legacyScheme: 'Permanent Employees 24',
    assignmentType: 'Scheme',
    leaveSchemeId: 1,
    leaveScheme: 'Permanent Employees 24',
    startDate: '2026-07-01',
    endDate: null,
    status: 'Ready',
    messages: [],
    ...overrides,
  };
}

const PREVIEW: LegacyAssignmentPreview = {
  token: 'T1',
  v2StartDate: '2026-07-01',
  readySchemes: 2,
  readyNotEntitled: 1,
  notConverted: 1,
  alreadyAssigned: 0,
  left: 1119,
  rows: [
    row(466, 'Ethel Mqwishi'),
    row(312, 'Sinovuyo Badi', { leaveScheme: 'EPWP', legacyScheme: 'EPWP', endDate: '2027-06-30' }),
    row(1834, 'Lungiswa Adonisi', {
      conditionOfService: 'Councilors – Conditions of Service - Public Office Bearers',
      legacyScheme: null,
      assignmentType: 'NotEntitled',
      leaveSchemeId: null,
      leaveScheme: null,
    }),
    row(1203, 'Simiso April', {
      legacyScheme: null,
      assignmentType: null,
      leaveSchemeId: null,
      leaveScheme: null,
      status: 'Error',
      messages: ['No legacy scheme, but Platinum Leave has schemes for this Condition of Service.'],
    }),
  ],
};

describe('EmployeeLegacyConversionPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<EmployeeLegacyConversionPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [EmployeeLegacyConversionPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatDialog, useValue: { open: vi.fn(() => ({ afterClosed: () => of(true) })) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(EmployeeLegacyConversionPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function button(text: string): HTMLButtonElement {
    return [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes(text))!;
  }

  it('checks on open and shows what each employee converts to', async () => {
    http.expectOne(`${URL}/preview`).flush(PREVIEW);
    await render();

    expect(page.textContent).toContain('2 scheme assignments');
    expect(page.textContent).toContain('1 Not Entitled');
    expect(page.textContent).toContain('1 not converted');
    expect(page.textContent).toContain('01/07/2026 – 30/06/2027'); // fixed-term ends with employment
    expect(button('Convert 3 employees')).toBeTruthy();
  });

  it('filters to the employees that are not converted', async () => {
    http.expectOne(`${URL}/preview`).flush(PREVIEW);
    await render();

    button('1 not converted').click();
    await render();

    const names = [...page.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('td')?.textContent);
    expect(names.length).toBe(1);
    expect(names[0]).toContain('Simiso April');
  });

  it('exports the employees shown by the current filter to Excel', async () => {
    http.expectOne(`${URL}/preview`).flush(PREVIEW);
    await render();
    button('1 not converted').click();
    await render();

    button('Export to Excel').click();
    const request = http.expectOne((req) => req.url === `${URL}/export`);
    expect(request.request.params.get('filter')).toBe('notConverted');
    expect(request.request.responseType).toBe('blob');
  });

  it('converts with the checked token and checks again afterwards', async () => {
    http.expectOne(`${URL}/preview`).flush(PREVIEW);
    await render();

    button('Convert 3 employees').click();
    const request = http.expectOne(URL);
    expect(request.request.body).toEqual({ token: 'T1' });
    request.flush({ converted: 3, preview: PREVIEW });
    http.expectOne(`${URL}/preview`).flush({ ...PREVIEW, readySchemes: 0, readyNotEntitled: 0, rows: [PREVIEW.rows[3]] });
    await render();

    expect(page.querySelector('[role="status"]')?.textContent).toContain('3 employees converted');
    expect(page.textContent).toContain('Simiso April');
  });

  it('shows the re-checked results when the data changed', async () => {
    http.expectOne(`${URL}/preview`).flush(PREVIEW);
    await render();

    button('Convert 3 employees').click();
    http.expectOne(URL).flush(
      { title: 'The data changed after the check.', preview: { ...PREVIEW, token: 'T2', readySchemes: 1 } },
      { status: 409, statusText: 'Conflict' },
    );
    await render();

    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    expect((calls.at(-1)?.[1]?.data as { message: string }).message).toBe('The data changed after the check.');
    expect(page.querySelector('.form-banner-error')).toBeNull();
    expect(page.textContent).toContain('1 scheme assignments');
  });
});
