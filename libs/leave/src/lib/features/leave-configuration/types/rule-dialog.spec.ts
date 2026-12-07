import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import {
  DateAdapter,
  MATERIAL_ANIMATIONS,
  MAT_DATE_LOCALE,
  provideNativeDateAdapter,
} from '@angular/material/core';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';

import { DayFirstDateAdapter } from '../../../core/dates';
import {
  LOOKUPS,
  buttonWithText,
  chooseRadio,
  leaveType,
  rule,
  selectOption,
  typeInto,
} from './leave-types.testing';
import { LeaveType, LeaveTypeRule } from './leave-types.models';
import { RuleDialog, RuleDialogData } from './rule-dialog';

describe('RuleDialog', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<RuleDialog>;
  let page: HTMLElement;
  let close: ReturnType<typeof vi.fn>;

  async function open(
    type: LeaveType,
    existing: LeaveTypeRule | null = null,
    edit = false,
  ): Promise<void> {
    close = vi.fn();
    await TestBed.configureTestingModule({
      imports: [RuleDialog],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNativeDateAdapter(),
        { provide: DateAdapter, useClass: DayFirstDateAdapter },
        { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
        // Dialogs close immediately instead of waiting for an animation jsdom never runs.
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        {
          provide: MAT_DIALOG_DATA,
          useValue: {
            leaveType: type,
            rule: existing,
            edit,
            salaryHeads: LOOKUPS.salaryHeads,
          } satisfies RuleDialogData,
        },
        { provide: MatDialogRef, useValue: { close } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(RuleDialog);
    page = fixture.nativeElement as HTMLElement;
    await render();
  }

  async function render(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function radioChecked(label: string): boolean {
    const button = Array.from(page.querySelectorAll('mat-radio-button')).find((element) =>
      element.textContent?.includes(label),
    )!;
    return button.querySelector<HTMLInputElement>('input')!.checked;
  }

  async function fillValidRule(): Promise<void> {
    typeInto(page, 'ruleDescription', 'Accumulative');
    chooseRadio(page, 'Months');
    selectOption(page, 'accrualInterval', 'Monthly');
    typeInto(page, 'accrualAmount', '0.6667');
    const forfeit = page.querySelector('[aria-labelledby="forfeitUnusedLeaveLabel"]')!;
    chooseRadio(forfeit, 'Yes');
    await render();
    const carryForward = page.querySelector('[aria-labelledby="allowCarryForwardLabel"]')!;
    chooseRadio(carryForward, 'No');
    await render();
  }

  afterEach(() => {
    http.verify();
    document
      .querySelectorAll('.cdk-overlay-container')
      .forEach((element) => (element.innerHTML = ''));
  });

  it('defaults a new Annual Leave rule to Full Pay with Commitment and shows the next priority', async () => {
    await open(leaveType());

    expect(page.querySelector('.priority-chip')?.textContent).toContain('Priority 2');
    expect(radioChecked('Full Pay')).toBe(true);
    expect(
      page.querySelector<HTMLInputElement>('mat-checkbox[formcontrolname="commitment"] input')!
        .checked,
    ).toBe(true);
  });

  it('lets the user override the Annual Leave defaults', async () => {
    await open(leaveType());
    await fillValidRule();

    chooseRadio(page, 'Half Pay');
    page
      .querySelector<HTMLInputElement>('mat-checkbox[formcontrolname="commitment"] input')!
      .click();
    await render();
    buttonWithText(page, 'Submit').click();

    const request = http.expectOne({ method: 'POST', url: '/api/leave/types/5/rules' });
    expect(request.request.body.paymentType).toBe('HalfPay');
    expect(request.request.body.commitment).toBe(false);
    request.flush(leaveType());
  });

  it('gives other classifications no default entitlement', async () => {
    await open(
      leaveType({
        leaveClassificationId: 2,
        ruleDefaults: { paymentType: null, commitment: false },
      }),
    );
    await fillValidRule();

    buttonWithText(page, 'Submit').click();
    await render();

    expect(page.textContent).toContain('Leave Entitlement is required.');
  });

  it('labels amounts with the leave type balance unit', async () => {
    await open(leaveType({ balanceUnit: 'Hours' }));

    expect(page.querySelector('label[for="accrualAmount"]')?.textContent).toContain('(hours)');
    expect(page.querySelector('label[for="ruleMaxAccumulation"]')?.textContent).toContain(
      '(hours)',
    );
    expect(page.querySelector('label[for="carryForwardExpiryDays"]')).toBeNull(); // only when carrying forward
  });

  it('offers carry-forward rules only when unused leave is forfeited', async () => {
    await open(leaveType());
    const forfeit = page.querySelector('[aria-labelledby="forfeitUnusedLeaveLabel"]')!;
    expect(page.querySelector('[aria-labelledby="allowCarryForwardLabel"]')).toBeNull();

    chooseRadio(forfeit, 'Yes');
    await render();
    chooseRadio(page.querySelector('[aria-labelledby="allowCarryForwardLabel"]')!, 'Yes');
    await render();
    typeInto(page, 'carryForwardBalanceThreshold', '10');
    await render();

    chooseRadio(forfeit, 'No');
    await render();
    expect(page.querySelector('[aria-labelledby="allowCarryForwardLabel"]')).toBeNull();
    expect(page.querySelector('#carryForwardBalanceThreshold')).toBeNull();
    expect(page.textContent).toContain('The whole balance carries forward to the next cycle.');

    typeInto(page, 'ruleDescription', 'Accumulative');
    chooseRadio(page, 'Months');
    selectOption(page, 'accrualInterval', 'Monthly');
    typeInto(page, 'accrualAmount', '1.6667');
    await render();
    buttonWithText(page, 'Submit').click();

    const request = http.expectOne({ method: 'POST', url: '/api/leave/types/5/rules' });
    expect(request.request.body.forfeitUnusedLeave).toBe(false);
    expect(request.request.body.allowCarryForward).toBe(false);
    expect(request.request.body.carryForwardBalanceThreshold).toBeNull();
    request.flush(leaveType());
  });

  it('asks for the worked divisor only for worked-based accrual', async () => {
    await open(leaveType());
    await fillValidRule();
    expect(page.querySelector('#accrualPerUnitsWorked')).toBeNull();

    selectOption(page, 'accrualInterval', 'Hours Worked');
    await render();
    expect(page.querySelector('label[for="accrualPerUnitsWorked"]')?.textContent).toContain(
      'hours worked',
    );

    buttonWithText(page, 'Submit').click();
    await render();
    expect(page.textContent).toContain('Enter the number of hours worked per accrual.');
    expect(page.textContent).toContain('Select at least one salary head counted as worked.');

    typeInto(page, 'accrualPerUnitsWorked', '17');
    // Disabled payroll heads are not offered; the search narrows the list.
    expect(headOptions()).toEqual(['Basic Salary', 'Wages']);
    typeInto(page, 'salaryHeadSearch', 'wag');
    await render();
    expect(headOptions()).toEqual(['Wages']);
    tickHead('Wages');
    typeInto(page, 'salaryHeadSearch', '');
    await render();
    tickHead('Basic Salary');
    await render();
    expect(page.querySelector('.head-chips')?.textContent).toContain('Wages');

    buttonWithText(page, 'Submit').click();
    const request = http.expectOne({ method: 'POST', url: '/api/leave/types/5/rules' });
    expect(request.request.body).toMatchObject({
      accrualInterval: 'HoursWorked',
      accrualPerUnitsWorked: 17,
      salaryHeadIds: [1, 251],
    });
    request.flush(leaveType());
  });

  it('shows the salary heads of a worked-based rule, including one since disabled in payroll', async () => {
    await open(
      leaveType(),
      rule({ accrualInterval: 'HoursWorked', accrualPerUnitsWorked: 17, salaryHeadIds: [1, 10] }),
    );

    const chips = Array.from(page.querySelectorAll('.head-chip')).map((chip) =>
      chip.textContent!.replace(/[\s ]+/g, ' ').trim(),
    );
    expect(chips).toEqual(['Basic Salary', 'Overtime @ 1.5 (disabled)']);
    expect(page.querySelector('#salaryHeadSearch')).toBeNull();
  });

  function headOptions(): string[] {
    return Array.from(page.querySelectorAll('.head-options mat-checkbox')).map((box) =>
      box.textContent!.trim(),
    );
  }

  function tickHead(name: string): void {
    const box = Array.from(page.querySelectorAll('.head-options mat-checkbox')).find(
      (element) => element.textContent?.trim() === name,
    )!;
    box.querySelector<HTMLInputElement>('input')!.click();
  }

  it('keeps rule dates within the leave type dates', async () => {
    await open(leaveType({ endDate: '2027-06-30' }));
    await fillValidRule();

    typeInto(page, 'ruleStartDate', '01/06/2026');
    typeInto(page, 'ruleEndDate', '');
    await render();
    buttonWithText(page, 'Submit').click();
    await render();

    expect(page.textContent).toContain(
      'Start Date cannot be before the Leave Type Start Date (01/07/2026).',
    );
    expect(page.textContent).toContain(
      'End Date is required because the Leave Type ends on 30/06/2027.',
    );
  });

  it('rejects overlapping validity dates for the same priority', async () => {
    const first = rule({ id: 11, deductionPriority: 1, endDate: '2026-12-31' });
    const second = rule({
      id: 12,
      deductionPriority: 1,
      description: 'Replacement',
      startDate: '2027-01-01',
    });
    await open(leaveType({ rules: [first, second] }), second, true);

    typeInto(page, 'ruleStartDate', '01/12/2026');
    await render();
    buttonWithText(page, 'Submit').click();
    await render();

    expect(page.textContent).toContain('validity dates for the same priority cannot overlap');
  });

  it('opens an existing rule read-only, then edits and saves it with its version after confirmation', async () => {
    await open(leaveType(), rule());

    expect(page.querySelector<HTMLInputElement>('#ruleDescription')!.disabled).toBe(true);
    expect(page.querySelector('#ruleEffectiveDate')).toBeNull();

    buttonWithText(page, 'Edit').click();
    await render();
    expect(page.querySelector<HTMLInputElement>('#ruleDescription')!.disabled).toBe(false);
    expect(page.querySelector('#ruleEffectiveDate')?.textContent?.trim()).toBe('13/10/2026');

    typeInto(page, 'ruleMaxAccumulation', '20');
    await render();
    buttonWithText(page, 'Submit').click();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/types/5/rules/11' });
    expect(request.request.body.version).toBe(rule().version);
    expect(request.request.body.maxAccumulation).toBe(20);
    const updated = leaveType({ rules: [rule({ maxAccumulation: 20 })] });
    request.flush(updated);
    await render();

    expect(close).toHaveBeenCalledWith(updated);
  });

  it('offers a reload after a concurrent change', async () => {
    await open(leaveType(), rule(), true);

    typeInto(page, 'ruleMaxAccumulation', '21');
    await render();
    buttonWithText(page, 'Submit').click();
    await render();
    document.querySelector<HTMLButtonElement>('app-confirm-dialog .btn-primary')!.click();
    await render();
    http
      .expectOne({ method: 'PUT', url: '/api/leave/types/5/rules/11' })
      .flush(
        {
          title:
            'This deduction priority was changed or deleted by another user after you opened it.',
        },
        { status: 409, statusText: 'Conflict' },
      );
    await render();

    expect(page.querySelector('[role="alert"]')?.textContent).toContain('another user');
    buttonWithText(page, 'Reload leave type').click();
    expect(close).toHaveBeenCalledWith('reload');
  });
});
