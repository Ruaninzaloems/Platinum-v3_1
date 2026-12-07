import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';

import { Termination } from './accrual-runs.service';
import { TerminationsSection } from './terminations';

function termination(overrides: Partial<Termination> = {}): Termination {
  return {
    id: 8,
    employeeId: 17,
    empCode: 'E017',
    employeeName: 'Thandi Mokoena',
    leaveTypeId: 18,
    leaveType: 'Annual Leave',
    leaveTypeRuleId: 17,
    rule: 'Accumulative Leave',
    balanceUnit: 'Days',
    terminationDate: '2026-11-10',
    entryDate: '2026-11-11',
    outcome: 'Encashed',
    balance: 12.5,
    postedUnits: -12.5,
    laterUnits: 0,
    postedBefore: null,
    removed: false,
    createdAt: '2026-11-11T06:00:00Z',
    ...overrides,
  };
}

describe('TerminationsSection', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<TerminationsSection>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [TerminationsSection],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: MatDialog, useValue: { open: () => ({ afterClosed: () => of(true) }) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(TerminationsSection);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function button(label: string): HTMLButtonElement {
    return Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.includes(label))!;
  }

  async function render(): Promise<void> {
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('lists closed balances with the outcome and what was posted', async () => {
    http.expectOne('/api/leave/accrual-runs/terminations').flush([
      termination(),
      termination({ leaveType: 'Sick Leave', outcome: 'WrittenOff', balance: -2, postedUnits: 2, laterUnits: 1.6667 }),
    ]);
    await render();

    const text = page.textContent!;
    expect(text).toContain('10/11/2026');
    expect(text).toContain('12.50 days');
    expect(text).toContain('Encashed');
    expect(text).toContain('on 11/11/2026');
    expect(text).toContain('Written off');
    expect(text).toContain('1.6667 dated after the end date not counted');
  });

  it('previews a reinstatement as a reversal without saving, then processes and reloads', async () => {
    http.expectOne('/api/leave/accrual-runs/terminations').flush([]);
    await render();
    expect(page.textContent).toContain("No terminated employees' leave has been closed in the last 18 months.");

    button('Preview').click();
    http.expectOne('/api/leave/accrual-runs/terminations/preview').flush([termination({ removed: true, postedBefore: -12.5 })]);
    await render();
    expect(page.textContent).toContain('1 termination line would be posted, corrected or reversed now. Nothing has been saved.');
    expect(page.textContent).toContain('Reversed');
    expect(page.textContent).toContain('was -12.50');

    button('Process now').click();
    http.expectOne('/api/leave/accrual-runs/terminations/process').flush({ employees: 1, changed: 1, failed: 0, failures: [] });
    http.expectOne('/api/leave/accrual-runs/terminations').flush([]);
    await render();

    expect(page.textContent).toContain('1 termination line posted for 1 employee.');
  });
});
