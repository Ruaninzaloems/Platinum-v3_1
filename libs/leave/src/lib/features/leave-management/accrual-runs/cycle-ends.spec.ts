import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';

import { CycleEnd } from './accrual-runs.service';
import { CycleEndsSection } from './cycle-ends';

function cycleEnd(overrides: Partial<CycleEnd> = {}): CycleEnd {
  return {
    id: 5,
    employeeId: 17,
    empCode: 'E017',
    employeeName: 'Thandi Mokoena',
    leaveTypeId: 374,
    leaveType: 'Study Leave',
    leaveTypeRuleId: 162,
    rule: 'Study Leave',
    cycleStartDate: '2026-01-01',
    cycleEndDate: '2026-12-31',
    allowCarryForward: true,
    maxCarryForward: 5,
    carryForwardExpiryDays: 60,
    carryForwardBalanceThreshold: 10,
    remaining: 14,
    carried: 5,
    expiryDate: '2027-03-01',
    usedFromCarried: 2,
    forfeited: 9,
    forfeitDate: '2027-01-01',
    expired: 3,
    expiryForfeitDate: '2027-03-02',
    forfeitedBefore: null,
    expiredBefore: null,
    createdAt: '2027-01-01T06:00:00Z',
    ...overrides,
  };
}

describe('CycleEndsSection', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<CycleEndsSection>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [CycleEndsSection],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: MatDialog, useValue: { open: () => ({ afterClosed: () => of(true) }) } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(CycleEndsSection);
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

  it('lists closed cycles with what was carried, forfeited and expired', async () => {
    http.expectOne('/api/leave/accrual-runs/cycle-ends').flush([cycleEnd()]);
    await render();

    expect(page.textContent).toContain('Carry max 5, from a balance of 10, expires after 60 days');
    expect(page.textContent).toContain('01/01/2026 – 31/12/2026');
    expect(page.textContent).toContain('use by 01/03/2027');
    expect(page.textContent).toContain('on 01/01/2027');
    expect(page.textContent).toContain('2.00 used; on 02/03/2027');
  });

  it('previews corrections without saving, then processes and reloads', async () => {
    http.expectOne('/api/leave/accrual-runs/cycle-ends').flush([]);
    await render();
    expect(page.textContent).toContain('No leave cycles have been closed in the last 18 months.');

    button('Preview').click();
    http.expectOne('/api/leave/accrual-runs/cycle-ends/preview').flush([
      cycleEnd({ allowCarryForward: false, maxCarryForward: null, carryForwardExpiryDays: null, carryForwardBalanceThreshold: null,
        carried: 0, expiryDate: null, expired: 0, usedFromCarried: 0, expiryForfeitDate: null, remaining: 2, forfeited: 2, forfeitedBefore: 3 }),
    ]);
    await render();
    expect(page.textContent).toContain('1 cycle end would be posted or corrected now. Nothing has been saved.');
    expect(page.textContent).toContain('No carry forward');
    expect(page.textContent).toContain('was 3.00');

    button('Process now').click();
    http.expectOne('/api/leave/accrual-runs/cycle-ends/process').flush({ employees: 1, changed: 1, failed: 0, failures: [] });
    http.expectOne('/api/leave/accrual-runs/cycle-ends').flush([cycleEnd()]);
    await render();

    expect(page.textContent).toContain('1 cycle end posted for 1 employee.');
    expect(page.textContent).not.toContain('Nothing has been saved');
  });
});
