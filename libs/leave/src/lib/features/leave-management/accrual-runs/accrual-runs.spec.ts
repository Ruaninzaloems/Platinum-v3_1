import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';

import { AccrualRunsPage } from './accrual-runs';
import { AccrualLine, AccrualRun } from './accrual-runs.service';

function run(overrides: Partial<AccrualRun> = {}): AccrualRun {
  return {
    id: 7,
    periodId: 495,
    cycleId: 1,
    cycleName: 'Permanent',
    periodStart: '2026-10-01',
    periodEnd: '2026-10-31',
    emsProcessedDate: '2026-10-23T11:48:51',
    status: 'Detected',
    detectedAt: '2026-10-23T12:00:00Z',
    startedAt: null,
    startedBy: null,
    completedAt: null,
    employeeCount: 0,
    postedLineCount: 0,
    skippedLineCount: 0,
    failedLineCount: 0,
    errorMessage: null,
    version: 3,
    canProcess: true,
    waitingFor: null,
    ...overrides,
  };
}

function line(overrides: Partial<AccrualLine> = {}): AccrualLine {
  return {
    id: null,
    employeeId: 17,
    empCode: 'E017',
    employeeName: 'Thandi Mokoena',
    leaveTypeId: 18,
    leaveType: 'Annual Leave',
    leaveTypeRuleId: 17,
    kind: 'Monthly',
    keyDate: '2026-10-31',
    effectiveDate: '2026-10-31',
    cycleStartDate: '2026-03-09',
    outcome: 'Posted',
    skipReason: null,
    message: 'Accumulative Leave: Monthly accrual for October 2026.',
    serviceUnit: 'Years',
    serviceCompleted: 11,
    proRataFactor: null,
    maxAccumulation: 48,
    balanceBefore: 20,
    calculatedUnits: 1.6667,
    postedUnits: 1.6667,
    unitsWorked: null,
    ...overrides,
  };
}

describe('AccrualRunsPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<AccrualRunsPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AccrualRunsPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: MatDialog, useValue: { open: vi.fn(() => ({ afterClosed: () => of(true) })) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AccrualRunsPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/accrual-runs/cycle-ends').flush([]);
    http.expectOne('/api/leave/accrual-runs/terminations').flush([]);
  });

  afterEach(() => http.verify());

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label))!;
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('lists the runs and says why a later period has to wait', async () => {
    http.expectOne('/api/leave/accrual-runs').flush({
      workerEnabled: false,
      runs: [
        run({ id: 8, periodId: 496, periodStart: '2026-11-01', periodEnd: '2026-11-30', canProcess: false, waitingFor: 'Process the Permanent run for the period ending 31/10/2026 first.' }),
        run(),
      ],
    });
    await render();

    expect(page.textContent).toContain('01/10/2026 – 31/10/2026');
    expect(page.textContent).toContain('Process the Permanent run for the period ending 31/10/2026 first.');
    expect(page.textContent).toContain('Automatic processing is switched off');
    expect(page.querySelectorAll('button').length).toBeGreaterThan(0);
  });

  it('previews without saving, then processes with the run version and shows what was posted', async () => {
    http.expectOne('/api/leave/accrual-runs').flush({ workerEnabled: true, runs: [run()] });
    await render();

    button('Preview').click();
    http.expectOne('/api/leave/accrual-runs/7/preview').flush({
      run: run(),
      employeeCount: 259,
      lines: [line(), line({ employeeId: 18, employeeName: 'Sipho Dlamini', outcome: 'Skipped', leaveType: null, kind: null, keyDate: null, postedUnits: null, message: 'The employee is not entitled to any Leave Type on 31/10/2026.' })],
    });
    await render();
    expect(page.textContent).toContain('Nothing has been saved');
    expect(page.textContent).toContain('1 Posted');
    expect(page.textContent).toContain('1 Skipped');
    expect(page.textContent).toContain('1.6667');

    button('Process now').click();
    const process = http.expectOne('/api/leave/accrual-runs/7/process');
    expect(process.request.body).toEqual({ version: 3 });
    process.flush(run({ status: 'Completed', employeeCount: 259, postedLineCount: 251, canProcess: false, waitingFor: 'This run is completed.', startedBy: 'HR User' }));
    http.expectOne('/api/leave/accrual-runs').flush({ workerEnabled: true, runs: [run({ status: 'Completed', canProcess: false })] });
    http.expectOne('/api/leave/accrual-runs/7').flush({ run: run({ status: 'Completed' }), lines: [line({ id: 101 })] });
    await render();

    expect(page.textContent).toContain('251 accruals for 259 employees');
    expect(page.textContent).toContain('Accruals: Permanent');
  });

  it('shows why detection is refused in a pop-up', async () => {
    http.expectOne('/api/leave/accrual-runs').flush({ workerEnabled: false, runs: [] });
    await render();

    button('Check for final runs').click();
    http.expectOne('/api/leave/accrual-runs/detect').flush(
      { errors: { '': ['Leave is still processed in legacy EMS, so V2 accruals cannot be processed.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    await render();

    const popup = vi.mocked(TestBed.inject(MatDialog).open).mock.calls.at(-1)?.[1]?.data as { title: string; message: string };
    expect(popup.title).toBe('Check failed');
    expect(popup.message).toContain('Leave is still processed in legacy EMS');
    expect(page.querySelector('.form-banner-error')).toBeNull();
  });

  it('shows in place that the runs could not be loaded', async () => {
    http.expectOne('/api/leave/accrual-runs').flush({ title: 'The EMS database is offline.' }, { status: 500, statusText: 'Server Error' });
    await render();

    expect(page.querySelector('.form-banner-error')?.textContent).toContain('The EMS database is offline.');
  });
});
