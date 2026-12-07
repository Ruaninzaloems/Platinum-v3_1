import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { LegacyOpeningBalances } from './legacy-opening-balances';
import { OpeningBalancePreview, OpeningBalanceRow } from './legacy-opening-balances.service';

const URL = '/api/leave/legacy-conversion/opening-balances';

function row(rowNumber: number, overrides: Partial<OpeningBalanceRow> = {}): OpeningBalanceRow {
  return {
    rowNumber,
    employeeId: 100 + rowNumber,
    employeeNumber: String(100 + rowNumber).padStart(8, '0'),
    fullName: `Employee ${rowNumber}`,
    legacyLeaveTypeId: 2,
    legacyLeaveType: 'Annual Leave 24 Days',
    leaveType: 'Annual Leave 24 Days',
    rule: 'Annual Leave 24 Days',
    units: 25,
    startDateUnits: 25,
    differs: false,
    status: 'Ready',
    decision: 'None',
    messages: [],
    ...overrides,
  };
}

const PREVIEW: OpeningBalancePreview = {
  token: 'T1',
  leaveStartDate: '2026-07-01',
  asAt: '2026-06-30',
  ready: 2,
  readyUnits: 37.5,
  needsDecision: 1,
  leftOut: 0,
  notConverted: 1,
  differs: 1,
  zeroBalances: 1870,
  genderExcluded: 179,
  left: 228,
  loadBlocker: null,
  rows: [
    row(1),
    row(2, { units: 12.5, startDateUnits: 10.5, differs: true, messages: ['The Leave Register method gives 12.5 days.'] }),
    row(3, { legacyLeaveTypeId: 3, legacyLeaveType: 'Sick Leave 80', leaveType: 'Sick Leave', rule: 'Sick Leave 80', units: -15, startDateUnits: -15, status: 'NeedsDecision', messages: ['Negative legacy balance (-15 days).'] }),
    row(4, { status: 'NotConverted', messages: ['The employee joined on 01/09/2026, after the leave start date, so there is no opening balance to capture.'] }),
  ],
};

describe('LegacyOpeningBalances', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LegacyOpeningBalances>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LegacyOpeningBalances],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MatDialog, useValue: { open: vi.fn(() => ({ afterClosed: () => of(true) })) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LegacyOpeningBalances);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  /** The message of the last pop-up opened (the error pop-up after a refused action). */
  function popupMessage(): string | undefined {
    const calls = vi.mocked(TestBed.inject(MatDialog).open).mock.calls;
    return (calls.at(-1)?.[1]?.data as { message?: string } | undefined)?.message;
  }

  function button(text: string): HTMLButtonElement {
    return [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes(text))!;
  }

  async function load(): Promise<void> {
    const request = http.expectOne(`${URL}/preview`);
    expect(request.request.body).toEqual({ decisions: [] });
    request.flush(PREVIEW);
    await render();
  }

  it('checks on open and starts on the negative balances that need a decision', async () => {
    await load();

    expect(page.textContent).toContain('2 ready (37.5 days)');
    expect(page.textContent).toContain('1 need a decision');
    expect(page.textContent).toContain('30/06/2026');
    const names = [...page.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('td')?.textContent);
    expect(names.length).toBe(1);
    expect(names[0]).toContain('Employee 3');
  });

  it('applies a decision before loading', async () => {
    await load();

    const select = page.querySelector<HTMLSelectElement>('select.decision')!;
    select.value = 'LeaveOut';
    select.dispatchEvent(new Event('change'));
    await render();
    expect(page.textContent).toContain('Your decisions on negative balances have changed');
    expect(button('Load 2 opening balances').disabled).toBe(true);

    button('Apply decisions').click();
    const request = http.expectOne(`${URL}/preview`);
    expect(request.request.body).toEqual({ decisions: [{ employeeId: 103, legacyLeaveTypeId: 3, decision: 'LeaveOut' }] });
    request.flush({ ...PREVIEW, token: 'T2', needsDecision: 0, leftOut: 1 });
    await render();

    expect(button('Load 2 opening balances').disabled).toBe(false);
  });

  it('loads the balances as one batch with the checked token', async () => {
    await load();
    button('Show all').click();
    await render();

    button('Load 2 opening balances').click();
    const request = http.expectOne(URL);
    expect(request.request.body).toEqual({ token: 'T1', decisions: [] });
    request.flush({ loaded: 2, uploadBatchId: 7, batchNumber: 'BU-7', approvedAutomatically: false, preview: PREVIEW });
    http.expectOne(`${URL}/preview`).flush({ ...PREVIEW, ready: 0, rows: PREVIEW.rows.slice(2) });
    await render();

    expect(page.querySelector('[role="status"]')?.textContent).toContain('2 opening balances loaded in');
    expect(page.querySelector('a[href*="BulkUpload/7"]')?.textContent).toContain('BU-7');
  });

  it('blocks loading up front when there is no Bulk Upload approval workflow', async () => {
    http.expectOne(`${URL}/preview`).flush({
      ...PREVIEW,
      loadBlocker: 'There is no active default Bulk Upload approval workflow, so the balances cannot be submitted.',
    });
    await render();

    expect(page.querySelector('[role="alert"]')?.textContent).toContain('The balances cannot be loaded yet.');
    expect(button('Load 2 opening balances').disabled).toBe(true);
  });

  it('shows why nothing was loaded', async () => {
    await load();

    button('Load 2 opening balances').click();
    http.expectOne(URL).flush(
      { title: 'No active default Bulk Upload approval workflow exists.' },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    expect(popupMessage()).toBe('Nothing was loaded: No active default Bulk Upload approval workflow exists.');
    expect(page.querySelector('.form-banner-error')).toBeNull();
  });

  it('shows in place, with Try again, why the balances could not be checked on open', async () => {
    http.expectOne(`${URL}/preview`).flush({ title: 'The legacy database is offline.' }, { status: 500, statusText: 'Server Error' });
    await render();

    expect(page.querySelector('.form-banner-error')?.textContent).toContain('The balances could not be checked');
    button('Try again').click();
    await load();
    expect(page.querySelector('.form-banner-error')).toBeNull();
  });
});
