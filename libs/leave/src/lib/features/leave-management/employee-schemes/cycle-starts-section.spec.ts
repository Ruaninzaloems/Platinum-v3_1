import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DateAdapter, MAT_DATE_LOCALE, MATERIAL_ANIMATIONS, provideNativeDateAdapter } from '@angular/material/core';

import { DayFirstDateAdapter } from '../../../core/dates';
import { CycleStartsSection } from './cycle-starts-section';
import { CycleStartRow, EmployeeCycleStarts } from './employee-schemes.models';

const URL = '/api/leave/employee-schemes/7/cycle-starts';

function row(overrides: Partial<CycleStartRow> = {}): CycleStartRow {
  return {
    id: 3,
    leaveTypeId: 69,
    leaveType: 'Sick Leave',
    startDate: '2026-12-03',
    source: 'Manual',
    reason: 'Linked to Sick Leave on appointment',
    status: 'Active',
    lockedReason: null,
    version: 1001,
    createdBy: 'Test User',
    createdDate: '2026-11-13T09:30:15Z',
    modifiedBy: null,
    modifiedDate: null,
    ...overrides,
  };
}

function data(overrides: Partial<EmployeeCycleStarts> = {}): EmployeeCycleStarts {
  return {
    employeeId: 7,
    joiningDate: '2015-03-01',
    rows: [],
    options: [{ leaveTypeId: 69, description: 'Sick Leave', cycleLengthMonths: 36, postedUntil: '2026-11-30' }],
    history: [],
    ...overrides,
  };
}

describe('CycleStartsSection', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<CycleStartsSection>;
  let page: HTMLElement;

  async function load(initial = data()): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [CycleStartsSection],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(CycleStartsSection);
    fixture.componentRef.setInput('employeeId', 7);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne(URL).flush(initial);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function button(text: string): HTMLButtonElement {
    return [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes(text))!;
  }

  function set(selector: string, value: string): void {
    const element = page.querySelector<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>(selector)!;
    if (element instanceof HTMLSelectElement) {
      element.selectedIndex = [...element.options].findIndex((o) => o.textContent?.includes(value));
      element.dispatchEvent(new Event('change'));
    } else {
      element.value = value;
      element.dispatchEvent(new Event('input'));
      element.dispatchEvent(new Event('blur'));
    }
  }

  afterEach(() => http?.verify());

  it('explains that cycles run from the joining date when there are no cycle start dates', async () => {
    await load();

    expect(page.textContent).toContain('01/03/2015');
    expect(page.textContent).toContain('No cycle start dates');
  });

  it('adds a cycle start date, warning that the cycle in progress ends the day before', async () => {
    await load();

    button('Add Cycle Start Date').click();
    fixture.detectChanges();
    set('#cycleLeaveTypeId', 'Sick Leave');
    set('#cycleStartDate', '03/12/2026');
    set('#cycleReason', 'Linked to Sick Leave on appointment');
    fixture.detectChanges();

    expect(page.textContent).toContain('posted up to 30/11/2026');
    expect(page.textContent).toContain('The cycle in progress ends the day before this date');

    page.querySelector<HTMLFormElement>('form.extra-form')!.dispatchEvent(new Event('submit'));
    const request = http.expectOne({ method: 'POST', url: URL });
    expect(request.request.body).toEqual({
      leaveTypeId: 69,
      startDate: '2026-12-03',
      reason: 'Linked to Sick Leave on appointment',
    });
    request.flush(data({ rows: [row()] }));
    fixture.detectChanges();

    expect(page.querySelector('form.extra-form')).toBeNull();
    expect(page.textContent).toContain('03/12/2026');
  });

  it('shows a locked row without change or cancel actions', async () => {
    await load(data({ rows: [row({ lockedReason: 'Accruals or cycle ends of Sick Leave are posted up to 31/12/2026.' })] }));

    expect(page.querySelector('.status-locked')?.textContent).toContain('Locked');
    expect(page.querySelector('[title="Change"]')).toBeNull();
    expect(page.querySelector('[title="Cancel"]')).toBeNull();
  });

  it('shows the server message for a refused date on the field', async () => {
    await load();

    button('Add Cycle Start Date').click();
    fixture.detectChanges();
    set('#cycleLeaveTypeId', 'Sick Leave');
    set('#cycleStartDate', '01/11/2026');
    set('#cycleReason', 'Linked late');
    page.querySelector<HTMLFormElement>('form.extra-form')!.dispatchEvent(new Event('submit'));
    http.expectOne({ method: 'POST', url: URL }).flush(
      { errors: { startDate: ['Accruals or cycle ends of Sick Leave are posted up to 30/11/2026.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    fixture.detectChanges();

    expect(page.querySelector('.form-error')?.textContent).toContain('posted up to 30/11/2026');
  });
});
