import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDatepickerModule } from '@angular/material/datepicker';
import {
  MAT_DIALOG_DATA,
  MatDialog,
  MatDialogModule,
  MatDialogRef,
} from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatRadioModule } from '@angular/material/radio';
import { MatSnackBar } from '@angular/material/snack-bar';
import { startWith } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import {
  applyServerErrors,
  controlError,
  decimalPlaces,
  positive,
  saveFailureMessage,
  wholeNumber,
} from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import {
  ACCRUAL_INTERVALS,
  AccrualInterval,
  LeaveType,
  LeaveTypeRule,
  LeaveTypeRuleValues,
  LookupItem,
  PAYMENT_TYPES,
  PaymentType,
  SERVICE_UNITS,
  ServiceUnit,
  isWorkedInterval,
  unitWord,
  workedUnitWord,
} from './leave-types.models';
import { LeaveTypesService } from './leave-types.service';
import { OPEN_END, rangesOverlap } from './rule-dates';

export interface RuleDialogData {
  leaveType: LeaveType;
  /** Null to add a rule. */
  rule: LeaveTypeRule | null;
  /** Open an existing rule directly in edit mode (otherwise it opens read-only). */
  edit: boolean;
  /** EMS earnings salary heads offered for "Salary heads counted as worked". */
  salaryHeads?: LookupItem[];
}

/** Closes with the updated Leave Type after a save, `'reload'` when the data changed underneath, or nothing. */
export type RuleDialogResult = LeaveType | 'reload' | undefined;

const MAX_AMOUNT = 9_999_999.99;
const MAX_ACCRUAL = 99_999.9999;
const MAX_COUNT = 32_767;

const LABELS = {
  description: 'Deduction Priority Description',
  serviceFrom: 'Start Period',
  serviceTo: 'End Period',
  serviceUnit: 'Period Interval',
  accrualInterval: 'Accrual Interval',
  accrualAmount: 'Accrual',
  accrualPerUnitsWorked: 'Worked per accrual',
  salaryHeadIds: 'Salary heads counted as worked',
  maxAccumulation: 'Max Accumulation',
  allowCarryForward: 'Allow Carry Forward',
  maxCarryForward: 'Maximum Carry Forward',
  carryForwardExpiryDays: 'Carry Forward Expiry Period',
  carryForwardBalanceThreshold: 'Carry Forward Balance Threshold',
  forfeitUnusedLeave: 'Forfeit Unused Leave',
  paymentType: 'Leave Entitlement',
  startDate: 'Start Date',
  endDate: 'End Date',
} as const;

type RuleField = keyof typeof LABELS;

/** Add / view / edit one deduction-priority rule of a Leave Type. */
@Component({
  selector: 'app-rule-dialog',
  imports: [
    DatePipe,
    ReactiveFormsModule,
    MatCheckboxModule,
    MatDatepickerModule,
    MatDialogModule,
    MatIconModule,
    MatRadioModule,
  ],
  templateUrl: './rule-dialog.html',
  styleUrl: './rule-dialog.scss',
})
export class RuleDialog {
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly leaveTypes = inject(LeaveTypesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly ref = inject<MatDialogRef<RuleDialog, RuleDialogResult>>(MatDialogRef);
  protected readonly data = inject<RuleDialogData>(MAT_DIALOG_DATA);

  protected readonly labels = LABELS;
  protected readonly serviceUnits = SERVICE_UNITS;
  protected readonly accrualIntervals = ACCRUAL_INTERVALS;
  protected readonly paymentTypes = PAYMENT_TYPES;
  protected readonly type = this.data.leaveType;
  protected readonly rule = this.data.rule;
  protected readonly unit = unitWord(this.type.balanceUnit);

  protected readonly editing = signal(this.rule === null || this.data.edit);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);

  protected readonly form = this.fb.group({
    description: ['', [Validators.required, Validators.maxLength(100)]],
    serviceFrom: this.fb.control<number | null>(0, [
      Validators.required,
      wholeNumber,
      Validators.min(0),
      Validators.max(MAX_COUNT),
    ]),
    serviceTo: this.fb.control<number | null>(null, [
      wholeNumber,
      Validators.min(0),
      Validators.max(MAX_COUNT),
    ]),
    serviceUnit: this.fb.control<ServiceUnit | null>(null, Validators.required),
    accrualInterval: this.fb.control<AccrualInterval | null>(null, Validators.required),
    accrualAmount: this.fb.control<number | null>(null, [
      Validators.required,
      Validators.min(0),
      Validators.max(MAX_ACCRUAL),
      decimalPlaces(4),
    ]),
    accrualPerUnitsWorked: this.fb.control<number | null>(null, [
      positive,
      Validators.max(MAX_AMOUNT),
      decimalPlaces(2),
    ]),
    salaryHeadIds: this.fb.control<number[]>([]),
    maxAccumulation: this.fb.control<number | null>(null, [
      Validators.min(0),
      Validators.max(MAX_AMOUNT),
      decimalPlaces(2),
    ]),
    proRataAccrual: false,
    proRataOnTermination: false,
    allowCarryForward: this.fb.control<boolean | null>(null, Validators.required),
    maxCarryForward: this.fb.control<number | null>(null, [
      Validators.min(0),
      Validators.max(MAX_AMOUNT),
      decimalPlaces(2),
    ]),
    carryForwardExpiryDays: this.fb.control<number | null>(null, [
      wholeNumber,
      Validators.min(1),
      Validators.max(MAX_COUNT),
    ]),
    carryForwardBalanceThreshold: this.fb.control<number | null>(null, [
      Validators.min(0),
      Validators.max(MAX_AMOUNT),
      decimalPlaces(2),
    ]),
    forfeitUnusedLeave: this.fb.control<boolean | null>(null, Validators.required),
    paymentType: this.fb.control<PaymentType | null>(null, Validators.required),
    commitment: false,
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null),
  });

  private readonly intervalValue = toSignal(
    this.form.controls.accrualInterval.valueChanges.pipe(
      startWith(this.form.controls.accrualInterval.value),
    ),
    { initialValue: null },
  );
  private readonly carryForwardValue = toSignal(
    this.form.controls.allowCarryForward.valueChanges.pipe(
      startWith(this.form.controls.allowCarryForward.value),
    ),
    { initialValue: null },
  );
  protected readonly forfeitValue = toSignal(
    this.form.controls.forfeitUnusedLeave.valueChanges.pipe(
      startWith(this.form.controls.forfeitUnusedLeave.value),
    ),
    { initialValue: null },
  );

  private readonly salaryHeadIdsValue = toSignal(
    this.form.controls.salaryHeadIds.valueChanges.pipe(
      startWith(this.form.controls.salaryHeadIds.value),
    ),
    { initialValue: [] as number[] },
  );

  private readonly allSalaryHeads = this.data.salaryHeads ?? [];
  protected readonly headSearch = signal('');

  /** The selected heads by name; an id no longer offered by payroll shows as its number. */
  protected readonly selectedHeads = computed(() =>
    this.salaryHeadIdsValue().map(
      (id) =>
        this.allSalaryHeads.find((head) => head.id === id) ?? {
          id,
          name: `Salary head ${id}`,
          enabled: false,
        },
    ),
  );

  /** Enabled heads matching the search; a disabled head is listed only while it is selected (it may be kept). */
  protected readonly headOptions = computed(() => {
    const search = this.headSearch().trim().toLowerCase();
    const selected = new Set(this.salaryHeadIdsValue());
    return this.allSalaryHeads.filter(
      (head) =>
        (head.enabled || selected.has(head.id)) &&
        (!search || head.name.toLowerCase().includes(search) || String(head.id) === search),
    );
  });

  protected readonly workedBased = computed(() => isWorkedInterval(this.intervalValue()));
  protected readonly workedUnit = computed(() => workedUnitWord(this.intervalValue()));
  protected readonly carryForward = computed(() => this.carryForwardValue() === true);
  protected readonly forfeit = computed(() => this.forfeitValue() === true);
  protected readonly priority = this.rule?.deductionPriority ?? this.type.nextDeductionPriority;

  constructor() {
    // "Per X worked" is needed only for worked-based accrual; carry-forward rules only when unused leave is forfeited
    // (without forfeit the whole balance carries forward), and their limits only when carrying forward.
    this.form.controls.accrualInterval.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe((interval) => {
        const per = this.form.controls.accrualPerUnitsWorked;
        per.setValidators(
          isWorkedInterval(interval)
            ? [Validators.required, positive, Validators.max(MAX_AMOUNT), decimalPlaces(2)]
            : [positive, Validators.max(MAX_AMOUNT), decimalPlaces(2)],
        );
        if (!isWorkedInterval(interval)) {
          per.setValue(null);
          this.form.controls.salaryHeadIds.setValue([]);
        }
        per.updateValueAndValidity();
      });
    this.form.controls.allowCarryForward.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe((allow) => {
        if (allow !== true) {
          this.form.patchValue({
            maxCarryForward: null,
            carryForwardExpiryDays: null,
            carryForwardBalanceThreshold: null,
          });
        }
      });
    this.form.controls.forfeitUnusedLeave.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe((forfeit) => {
        if (forfeit === false) {
          this.form.controls.allowCarryForward.setValue(false);
        }
      });

    // After the handlers above, so loading a worked-based rule also applies its required divisor.
    this.reset();
  }

  protected get title(): string {
    if (!this.rule) {
      return 'Add Deduction Priority';
    }
    return this.editing() ? 'Edit Deduction Priority' : 'Deduction Priority';
  }

  protected edit(): void {
    this.editing.set(true);
    this.form.enable();
  }

  /** From an Edit started inside the dialog, Cancel returns to the read-only view; otherwise it closes. */
  protected cancel(): void {
    if (this.rule && !this.data.edit && this.editing()) {
      this.editing.set(false);
      this.reset();
      return;
    }
    this.ref.close();
  }

  protected reload(): void {
    this.ref.close('reload');
  }

  protected errorFor(field: RuleField): string | null {
    return controlError(this.form.controls[field], LABELS[field]);
  }

  protected isHeadSelected(id: number): boolean {
    return this.salaryHeadIdsValue().includes(id);
  }

  protected toggleHead(id: number, selected: boolean): void {
    const control = this.form.controls.salaryHeadIds;
    const others = control.value.filter((value) => value !== id);
    control.setValue(selected ? [...others, id].sort((a, b) => a - b) : others);
    control.markAsTouched();
  }

  protected submit(): void {
    this.bannerError.set(null);
    this.applyCrossChecks();
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const values = this.toValues();
    const rule = this.rule;
    if (!rule) {
      this.save(values);
      return;
    }

    confirmAction(this.dialog, {
      title: 'Update deduction priority',
      message: `Save the changes to Deduction Priority ${rule.deductionPriority}? The change is recorded with effective date ${this.formatDate(this.type.today)}.`,
      confirmLabel: 'Save changes',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(values);
      }
    });
  }

  private save(values: LeaveTypeRuleValues): void {
    const rule = this.rule;
    const request = rule
      ? this.leaveTypes.updateRule(this.type.id, rule.id, rule.version, values)
      : this.leaveTypes.addRule(this.type.id, values);

    this.saving.set(true);
    request.subscribe({
      next: (updated) => {
        this.saving.set(false);
        this.snackBar.open(
          rule
            ? 'Leave Type Deduction Priority Successfully Updated.'
            : 'Leave Type Deduction Priority Successfully Added.',
          'Close',
          { duration: 4000 },
        );
        this.ref.close(updated);
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        this.showError(error);
      },
    });
  }

  /** Checks that need the Leave Type and its other rules; mirrors the server's checks. */
  private applyCrossChecks(): void {
    const value = this.form.getRawValue();
    const controls = this.form.controls;

    if (
      value.serviceFrom !== null &&
      value.serviceTo !== null &&
      value.serviceTo < value.serviceFrom
    ) {
      this.setMessage(controls.serviceTo, 'End Period cannot be less than Start Period.');
    }
    if (isWorkedInterval(value.accrualInterval) && value.accrualPerUnitsWorked === null) {
      this.setMessage(
        controls.accrualPerUnitsWorked,
        `Enter the number of ${workedUnitWord(value.accrualInterval)} worked per accrual.`,
      );
    }
    if (isWorkedInterval(value.accrualInterval) && value.salaryHeadIds.length === 0) {
      this.setMessage(controls.salaryHeadIds, 'Select at least one salary head counted as worked.');
    }
    if (!value.startDate) {
      return;
    }

    const start = toIsoDate(value.startDate);
    const end = value.endDate ? toIsoDate(value.endDate) : OPEN_END;
    const typeEnd = this.type.endDate ?? OPEN_END;

    if (value.endDate && end < start) {
      this.setMessage(controls.endDate, 'End Date cannot be before the rule Start Date.');
    }
    if (start < this.type.startDate) {
      this.setMessage(
        controls.startDate,
        `Start Date cannot be before the Leave Type Start Date (${this.formatDate(this.type.startDate)}).`,
      );
    }
    if (end > typeEnd) {
      this.setMessage(
        controls.endDate,
        value.endDate
          ? `End Date cannot be after the Leave Type End Date (${this.formatDate(typeEnd)}).`
          : `End Date is required because the Leave Type ends on ${this.formatDate(typeEnd)}.`,
      );
    }

    const others = this.type.rules.filter((rule) => rule.id !== this.rule?.id);
    const overlapping = others.find(
      (rule) =>
        rule.deductionPriority === this.priority &&
        rangesOverlap(rule.startDate, rule.endDate, start, value.endDate ? end : null),
    );
    if (overlapping) {
      this.setMessage(
        controls.startDate,
        `Deduction Priority ${this.priority} already has a rule valid from ${this.formatDate(overlapping.startDate)} to ${overlapping.endDate ? this.formatDate(overlapping.endDate) : 'open-ended'}; validity dates for the same priority cannot overlap.`,
      );
    }

    const description = value.description.trim().toLowerCase();
    if (
      !value.endDate &&
      description &&
      others.some((rule) => !rule.endDate && rule.description.toLowerCase() === description)
    ) {
      this.setMessage(
        controls.description,
        'Another open-ended deduction priority of this Leave Type already has this description.',
      );
    }
  }

  private setMessage(
    control: { setErrors(errors: object | null): void; markAsTouched(): void },
    message: string,
  ): void {
    control.setErrors({ message });
    control.markAsTouched();
  }

  private showError(error: HttpErrorResponse): void {
    if (error.status === 400 && error.error?.errors) {
      const unplaced = applyServerErrors(this.form, error);
      if (unplaced.length) {
        this.bannerError.set(unplaced.join(' '));
      }
      return;
    }
    this.conflict.set(error.status === 409 || error.status === 404);
    this.bannerError.set(saveFailureMessage(error, 'deduction priority'));
  }

  private reset(): void {
    const rule = this.rule;
    const defaults = this.type.ruleDefaults;
    this.form.reset({
      description: rule?.description ?? '',
      serviceFrom: rule?.serviceFrom ?? 0,
      serviceTo: rule?.serviceTo ?? null,
      serviceUnit: rule?.serviceUnit ?? null,
      accrualInterval: rule?.accrualInterval ?? null,
      accrualAmount: rule?.accrualAmount ?? null,
      accrualPerUnitsWorked: rule?.accrualPerUnitsWorked ?? null,
      salaryHeadIds: rule?.salaryHeadIds ?? [],
      maxAccumulation: rule?.maxAccumulation ?? null,
      proRataAccrual: rule?.proRataAccrual ?? false,
      proRataOnTermination: rule?.proRataOnTermination ?? false,
      allowCarryForward: rule?.allowCarryForward ?? null,
      maxCarryForward: rule?.maxCarryForward ?? null,
      carryForwardExpiryDays: rule?.carryForwardExpiryDays ?? null,
      carryForwardBalanceThreshold: rule?.carryForwardBalanceThreshold ?? null,
      forfeitUnusedLeave: rule?.forfeitUnusedLeave ?? null,
      // V3 Leave Entitlement Defaults: Annual Leave starts as Full Pay with Commitment; users may override.
      paymentType: rule?.paymentType ?? defaults.paymentType,
      commitment: rule?.commitment ?? defaults.commitment,
      startDate: fromIsoDate(rule?.startDate ?? this.type.startDate),
      endDate: rule
        ? rule.endDate
          ? fromIsoDate(rule.endDate)
          : null
        : this.type.endDate
          ? fromIsoDate(this.type.endDate)
          : null,
    });
    this.headSearch.set('');
    this.bannerError.set(null);
    this.conflict.set(false);
    if (this.editing()) {
      this.form.enable();
    } else {
      this.form.disable();
    }
  }

  private toValues(): LeaveTypeRuleValues {
    const value = this.form.getRawValue();
    return {
      ...value,
      description: value.description.trim(),
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      endDate: value.endDate ? toIsoDate(value.endDate) : null,
    };
  }

  protected formatDate(iso: string): string {
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }
}
