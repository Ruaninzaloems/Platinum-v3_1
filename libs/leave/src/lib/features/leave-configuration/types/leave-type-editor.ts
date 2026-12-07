import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, WritableSignal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatRadioModule } from '@angular/material/radio';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, forkJoin, map, startWith } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import {
  applyServerErrors,
  controlError,
  decimalPlaces,
  positive,
  saveDownload,
  saveFailureMessage,
  wholeNumber,
} from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup, showMessage } from '../../../shared/error-popup';
import { HistoryPanel } from './history-panel';
import {
  ACCRUAL_INTERVALS,
  ANNUAL_LEAVE_CLASSIFICATION_ID,
  BALANCE_UNITS,
  BalanceUnit,
  CYCLE_START_BASES,
  CycleStartBasis,
  ExportFormat,
  HistoryEntry,
  LEAVE_BASE_TYPES,
  LeaveBaseType,
  LeaveType,
  LeaveTypeLookups,
  LeaveTypeRule,
  LeaveTypeValues,
  PAYMENT_TYPES,
  SERVICE_UNITS,
  isWorkedInterval,
  labelOf,
  unitWord,
  workedUnitWord,
} from './leave-types.models';
import { LeaveTypesService } from './leave-types.service';
import { OPEN_END } from './rule-dates';
import { RuleDialog, RuleDialogData, RuleDialogResult } from './rule-dialog';

const MAX_AMOUNT = 9_999_999.99;
const MAX_COUNT = 32_767;
const AMOUNT = [Validators.min(0), Validators.max(MAX_AMOUNT), decimalPlaces(2)];

const LABELS = {
  description: 'Description',
  leaveClassificationId: 'Leave Classification',
  leaveBaseType: 'Leave Base Type',
  balanceUnit: 'Balance Unit',
  applicableGenderId: 'Applicable Gender',
  maxAccumulation: 'Max Accumulation',
  cycleStartBasis: 'Leave Type Period',
  cycleStartDate: 'Cycle Start Date',
  cycleLengthMonths: 'Cycle Length (Months)',
  documentRequiredAfterDays: 'Document Required After (Days)',
  documentRequiredAfterOccurrences: 'Document Required After Occurrences',
  documentOccurrencePeriodWeeks: 'Occurrences Period (Weeks)',
  negativeBalanceLimit: 'Negative Balance Limit',
  minEncashment: 'Minimum Encashment',
  maxEncashment: 'Maximum Encashment',
  startDate: 'Start Date',
  endDate: 'End Date',
} as const;

type TypeField = keyof typeof LABELS;
type Mode = 'create' | 'view' | 'edit';

interface HistoryState {
  open: boolean;
  loading: boolean;
  failed: boolean;
  entries: HistoryEntry[];
}

const CLOSED_HISTORY: HistoryState = { open: false, loading: false, failed: false, entries: [] };

/** Configuration › Leave › Leave Types › Add / View / Edit, with the deduction-priority rules and history. */
@Component({
  selector: 'app-leave-type-editor',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    RouterLink,
    MatCheckboxModule,
    MatDatepickerModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatRadioModule,
    HistoryPanel,
  ],
  templateUrl: './leave-type-editor.html',
  styleUrl: './leave-type-editor.scss',
})
export class LeaveTypeEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly leaveTypes = inject(LeaveTypesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly labels = LABELS;
  protected readonly baseTypes = LEAVE_BASE_TYPES;
  protected readonly balanceUnits = BALANCE_UNITS;
  protected readonly cycleBases = CYCLE_START_BASES;

  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly mode = signal<Mode>(this.id ? 'view' : 'create');
  protected readonly type = signal<LeaveType | null>(null);
  protected readonly lookups = signal<LeaveTypeLookups | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly ruleBusy = signal(false);
  protected readonly exporting = signal<ExportFormat | null>(null);
  protected readonly typeHistory = signal<HistoryState>(CLOSED_HISTORY);
  protected readonly ruleHistory = signal<HistoryState>(CLOSED_HISTORY);

  protected readonly form = this.fb.group({
    description: ['', [Validators.required, Validators.maxLength(100)]],
    leaveClassificationId: this.fb.control<number | null>(null, Validators.required),
    leaveBaseType: this.fb.control<LeaveBaseType | null>(null, Validators.required),
    includePublicHolidays: false,
    balanceUnit: this.fb.control<BalanceUnit | null>(null, Validators.required),
    applicableGenderId: this.fb.control<number | null>(null),
    maxAccumulation: this.fb.control<number | null>(null, AMOUNT),
    displayBalanceOnPayslip: false,
    cycleStartBasis: this.fb.control<CycleStartBasis | null>(null, Validators.required),
    cycleStartDate: this.fb.control<Date | null>(null),
    cycleLengthMonths: this.fb.control<number | null>(12, [
      Validators.required,
      wholeNumber,
      Validators.min(1),
      Validators.max(MAX_COUNT),
    ]),
    documentRequired: false,
    documentRequiredAfterDays: this.fb.control<number | null>(null, [
      positive,
      Validators.max(MAX_AMOUNT),
      decimalPlaces(2),
    ]),
    documentRequiredAfterOccurrences: this.fb.control<number | null>(null, [
      wholeNumber,
      Validators.min(1),
      Validators.max(MAX_COUNT),
    ]),
    documentOccurrencePeriodWeeks: this.fb.control<number | null>(null, [
      wholeNumber,
      Validators.min(1),
      Validators.max(MAX_COUNT),
    ]),
    allowNegativeBalance: false,
    negativeBalanceLimit: this.fb.control<number | null>(null, AMOUNT),
    allowEncashment: false,
    minEncashment: this.fb.control<number | null>(null, AMOUNT),
    maxEncashment: this.fb.control<number | null>(null, AMOUNT),
    encashOnTermination: false,
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null),
  });

  // Raw values: a locked (disabled) balance unit must still drive the unit labels.
  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(
      map(() => this.form.getRawValue()),
      startWith(this.form.getRawValue()),
    ),
    {
      initialValue: this.form.getRawValue(),
    },
  );

  protected readonly unit = computed(() => unitWord(this.formValue().balanceUnit));
  protected readonly isCalendarDays = computed(
    () => this.formValue().leaveBaseType === 'CalendarDays',
  );
  protected readonly isFixedCycle = computed(
    () => this.formValue().cycleStartBasis === 'FixedDate',
  );
  protected readonly isAnnualLeave = computed(
    () => this.formValue().leaveClassificationId === ANNUAL_LEAVE_CLASSIFICATION_ID,
  );
  protected readonly documentRequired = computed(() => this.formValue().documentRequired === true);
  protected readonly allowNegative = computed(() => this.formValue().allowNegativeBalance === true);
  protected readonly allowEncashment = computed(() => this.formValue().allowEncashment === true);

  protected readonly editing = computed(() => this.mode() !== 'view');
  protected readonly rules = computed(() =>
    [...(this.type()?.rules ?? [])].sort(
      (a, b) => a.deductionPriority - b.deductionPriority || a.startDate.localeCompare(b.startDate),
    ),
  );
  protected readonly classificationName = computed(() => {
    const id = this.type()?.leaveClassificationId;
    return this.lookups()?.leaveClassifications.find((item) => item.id === id)?.name ?? '';
  });
  protected readonly isActive = computed(() => {
    const type = this.type();
    if (!type) {
      return false;
    }
    return type.startDate <= type.today && type.today <= (type.endDate ?? OPEN_END);
  });

  /** The selected classification's calendar colour and abbreviation (display only, as in EMS). */
  protected readonly classificationDisplay = computed(() => {
    const id = this.formValue().leaveClassificationId;
    const item = this.lookups()?.leaveClassifications.find((candidate) => candidate.id === id);
    if (!item) {
      return null;
    }
    // Only a plain hex colour is used as a style value.
    const color =
      item.color && /^#[0-9a-f]{3,8}$/i.test(item.color.trim()) ? item.color.trim() : null;
    return { color, abbreviation: item.abbreviation?.trim() || null };
  });

  /** Classifications/genders to offer: enabled ones plus the record's current (possibly disabled) value. */
  protected readonly classificationOptions = computed(() =>
    (this.lookups()?.leaveClassifications ?? []).filter(
      (item) => item.enabled || item.id === this.type()?.leaveClassificationId,
    ),
  );
  protected readonly genderOptions = computed(() =>
    (this.lookups()?.genders ?? []).filter(
      (item) => item.enabled || item.id === this.type()?.applicableGenderId,
    ),
  );

  constructor() {
    const controls = this.form.controls;

    // Dependent fields are cleared when their switch turns off, so hidden values are never submitted.
    controls.cycleStartBasis.valueChanges.pipe(takeUntilDestroyed()).subscribe((basis) => {
      controls.cycleStartDate.setValidators(basis === 'FixedDate' ? Validators.required : null);
      if (basis !== 'FixedDate') {
        controls.cycleStartDate.setValue(null, { emitEvent: false });
      }
      controls.cycleStartDate.updateValueAndValidity({ emitEvent: false });
    });
    controls.leaveBaseType.valueChanges.pipe(takeUntilDestroyed()).subscribe((base) => {
      if (base !== 'CalendarDays') {
        controls.includePublicHolidays.setValue(false);
      }
    });
    controls.leaveClassificationId.valueChanges.pipe(takeUntilDestroyed()).subscribe((id) => {
      if (id !== ANNUAL_LEAVE_CLASSIFICATION_ID) {
        controls.displayBalanceOnPayslip.setValue(false);
      }
    });
    controls.documentRequired.valueChanges.pipe(takeUntilDestroyed()).subscribe((required) => {
      if (!required) {
        this.form.patchValue({
          documentRequiredAfterDays: null,
          documentRequiredAfterOccurrences: null,
          documentOccurrencePeriodWeeks: null,
        });
      }
    });
    controls.allowNegativeBalance.valueChanges.pipe(takeUntilDestroyed()).subscribe((allowed) => {
      if (!allowed) {
        controls.negativeBalanceLimit.setValue(null);
      }
    });
    controls.allowEncashment.valueChanges.pipe(takeUntilDestroyed()).subscribe((allowed) => {
      if (!allowed) {
        this.form.patchValue({ minEncashment: null, maxEncashment: null });
      }
    });

    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.bannerError.set(null);
    this.conflict.set(false);

    const lookups$ = this.leaveTypes.lookups();
    if (!this.id) {
      lookups$.subscribe({
        next: (lookups) => {
          this.lookups.set(lookups);
          this.resetForm(null);
          this.loading.set(false);
        },
        error: () => this.failLoad(),
      });
      return;
    }

    forkJoin({ lookups: lookups$, type: this.leaveTypes.get(this.id) }).subscribe({
      next: ({ lookups, type }) => {
        this.lookups.set(lookups);
        this.type.set(type);
        const startInEdit =
          this.route.snapshot.queryParamMap.get('edit') === '1' && this.mode() === 'view';
        this.mode.set(startInEdit ? 'edit' : 'view');
        this.resetForm(type);
        this.loading.set(false);
        this.refreshOpenHistory();
      },
      error: () => this.failLoad(),
    });
  }

  protected edit(): void {
    this.mode.set('edit');
    this.bannerError.set(null);
    this.resetForm(this.type());
  }

  protected cancel(): void {
    if (this.mode() === 'create') {
      void this.router.navigate(['/leave/configuration/leave/types']);
      return;
    }
    this.mode.set('view');
    this.bannerError.set(null);
    this.conflict.set(false);
    this.resetForm(this.type());
  }

  protected errorFor(field: TypeField): string | null {
    return controlError(this.form.controls[field], LABELS[field]);
  }

  protected submit(): void {
    this.bannerError.set(null);
    this.applyCrossChecks();
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const values = this.toValues();
    const type = this.type();
    if (!type) {
      this.save(values);
      return;
    }

    const unitChanged = values.balanceUnit !== type.balanceUnit && type.rules.length > 0;
    confirmAction(this.dialog, {
      title: 'Update leave type',
      message:
        `Save the changes to ${type.description}? The change is recorded with effective date ${this.formatDate(type.today)}.` +
        (unitChanged
          ? ` Changing the Balance Unit means the amounts of all ${type.rules.length} deduction priorities will be read as ${unitWord(values.balanceUnit)}.`
          : ''),
      confirmLabel: 'Save changes',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(values);
      }
    });
  }

  protected openRule(rule: LeaveTypeRule | null, edit = false): void {
    const type = this.type();
    if (!type || this.editing()) {
      return;
    }
    this.dialog
      .open<RuleDialog, RuleDialogData, RuleDialogResult>(RuleDialog, {
        data: { leaveType: type, rule, edit, salaryHeads: this.lookups()?.salaryHeads ?? [] },
        width: '880px',
        maxWidth: '96vw',
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((result) => {
        if (result === 'reload') {
          this.load();
        } else if (result) {
          this.showSaved(result);
        }
      });
  }

  protected deleteRule(rule: LeaveTypeRule): void {
    const type = this.type();
    if (!type || this.editing()) {
      return;
    }
    confirmAction(this.dialog, {
      title: 'Delete deduction priority',
      message: `Delete Deduction Priority ${rule.deductionPriority} (${rule.description})? It can only be deleted while no balances or transactions are linked to it. The deletion is kept in the rule history.`,
      confirmLabel: 'Delete',
      danger: true,
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.ruleBusy.set(true);
      this.leaveTypes.deleteRule(type.id, rule.id, rule.version).subscribe({
        next: (updated) => {
          this.ruleBusy.set(false);
          this.showSaved(updated);
          this.snackBar.open('Leave Type Deduction Priority Successfully Deleted.', 'Close', {
            duration: 4000,
          });
        },
        error: (error: HttpErrorResponse) => {
          this.ruleBusy.set(false);
          showMessage(this.dialog, 'Not deleted', saveFailureMessage(error, 'deduction priority'), {
            canReload: error.status === 409 || error.status === 404,
          }).subscribe((result) => {
            if (result === 'reload') {
              this.load();
            }
          });
        },
      });
    });
  }

  protected toggleTypeHistory(): void {
    this.toggleHistory(this.typeHistory, (id) => this.leaveTypes.history(id));
  }

  protected toggleRuleHistory(): void {
    this.toggleHistory(this.ruleHistory, (id) => this.leaveTypes.ruleHistory(id));
  }

  protected export(format: ExportFormat): void {
    const type = this.type();
    if (!type) {
      return;
    }
    this.exporting.set(format);
    this.leaveTypes.exportRules(type.id, format).subscribe({
      next: (response) => {
        this.exporting.set(null);
        saveDownload(
          response.body!,
          response.headers.get('Content-Disposition'),
          `leave-type-${type.id}-deduction-priorities.${format}`,
        );
      },
      error: () => {
        this.exporting.set(null);
        showMessage(this.dialog, 'Export failed', 'The export could not be created. Please try again.').subscribe();
      },
    });
  }

  // ---- Rules grid display ----

  protected servicePeriod(rule: LeaveTypeRule): string {
    const unit = labelOf(SERVICE_UNITS, rule.serviceUnit).toLowerCase();
    return rule.serviceTo === null
      ? `${rule.serviceFrom}+ ${unit}`
      : `${rule.serviceFrom} – ${rule.serviceTo} ${unit}`;
  }

  protected accrual(rule: LeaveTypeRule): string {
    const unit = unitWord(this.type()?.balanceUnit);
    if (isWorkedInterval(rule.accrualInterval)) {
      return `${rule.accrualAmount} ${unit} per ${rule.accrualPerUnitsWorked} ${workedUnitWord(rule.accrualInterval)} worked`;
    }
    return `${rule.accrualAmount} ${unit} ${labelOf(ACCRUAL_INTERVALS, rule.accrualInterval).toLowerCase()}`;
  }

  protected carryForward(rule: LeaveTypeRule): string {
    if (!rule.allowCarryForward) {
      return 'No';
    }
    const unit = unitWord(this.type()?.balanceUnit);
    const parts = [
      rule.maxCarryForward !== null ? `max ${rule.maxCarryForward} ${unit}` : null,
      rule.carryForwardExpiryDays !== null
        ? `expires after ${rule.carryForwardExpiryDays} days`
        : null,
      rule.carryForwardBalanceThreshold !== null
        ? `threshold ${rule.carryForwardBalanceThreshold} ${unit}`
        : null,
    ].filter(Boolean);
    return parts.length ? `Yes (${parts.join(', ')})` : 'Yes';
  }

  protected entitlement(rule: LeaveTypeRule): string {
    return labelOf(PAYMENT_TYPES, rule.paymentType) + (rule.commitment ? ' · Commitment' : '');
  }

  protected label<T>(options: { value: T; label: string }[], value: T | null | undefined): string {
    return labelOf(options, value);
  }

  protected genderName(id: number | null): string {
    return id === null
      ? 'All'
      : (this.lookups()?.genders.find((item) => item.id === id)?.name ?? `#${id}`);
  }

  protected byUser(name: string | null, userId: number | null): string {
    if (name) {
      return ` by ${name}`;
    }
    return userId ? ` by user ${userId}` : '';
  }

  protected formatDate(iso: string): string {
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }

  protected get today(): string {
    return this.type()?.today ?? toIsoDate(new Date());
  }

  // ---- internals ----

  private save(values: LeaveTypeValues): void {
    const type = this.type();
    const request = type
      ? this.leaveTypes.update(type.id, type.version, values)
      : this.leaveTypes.create(values);

    this.saving.set(true);
    request.subscribe({
      next: (saved) => {
        this.saving.set(false);
        if (!type) {
          this.snackBar.open('Leave Type Submitted Successfully.', 'Close', { duration: 4000 });
          void this.router.navigate(['/leave/configuration/leave/types', saved.id], { replaceUrl: true });
          return;
        }
        this.mode.set('view');
        this.showSaved(saved);
        this.snackBar.open('Leave Type Successfully Updated.', 'Close', { duration: 4000 });
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        if (error.status === 400 && error.error?.errors) {
          const unplaced = applyServerErrors(this.form, error);
          this.bannerError.set(
            unplaced.length
              ? unplaced.join(' ')
              : 'Correct the highlighted fields, then submit again.',
          );
          return;
        }
        this.conflict.set(error.status === 409 || error.status === 404);
        this.bannerError.set(saveFailureMessage(error, 'leave type'));
      },
    });
  }

  private showSaved(type: LeaveType): void {
    this.type.set(type);
    this.bannerError.set(null);
    this.conflict.set(false);
    if (this.mode() === 'view') {
      this.resetForm(type);
    }
    this.refreshOpenHistory();
  }

  /** Checks that span fields or need the rules; mirrors the server's checks. */
  private applyCrossChecks(): void {
    const value = this.form.getRawValue();
    const controls = this.form.controls;
    const setMessage = (control: (typeof controls)[TypeField], message: string) => {
      control.setErrors({ message });
      control.markAsTouched();
    };

    if (value.cycleStartBasis === 'FixedDate' && !value.cycleStartDate) {
      setMessage(controls.cycleStartDate, 'Cycle Start Date is required for a fixed-date cycle.');
    }
    if (value.documentRequired) {
      if (
        value.documentRequiredAfterOccurrences === null &&
        value.documentOccurrencePeriodWeeks !== null
      ) {
        setMessage(
          controls.documentRequiredAfterOccurrences,
          'Enter the number of occurrences for the occurrences period.',
        );
      }
      if (
        value.documentRequiredAfterOccurrences !== null &&
        value.documentOccurrencePeriodWeeks === null
      ) {
        setMessage(
          controls.documentOccurrencePeriodWeeks,
          'Enter the occurrences period in weeks.',
        );
      }
    }
    if (
      value.minEncashment !== null &&
      value.maxEncashment !== null &&
      value.minEncashment > value.maxEncashment
    ) {
      setMessage(
        controls.maxEncashment,
        'Maximum Encashment cannot be less than Minimum Encashment.',
      );
    }
    if (!value.startDate) {
      return;
    }

    const start = toIsoDate(value.startDate);
    const end = value.endDate ? toIsoDate(value.endDate) : OPEN_END;
    if (value.endDate && end < start) {
      setMessage(controls.endDate, 'End Date cannot be before the Leave Type Start Date.');
      return;
    }
    for (const rule of this.rules()) {
      if (rule.startDate < start) {
        setMessage(
          controls.startDate,
          `Start Date cannot be after the start of Deduction Priority ${rule.deductionPriority} (${this.formatDate(rule.startDate)}).`,
        );
      }
      if ((rule.endDate ?? OPEN_END) > end) {
        setMessage(
          controls.endDate,
          `End Date cannot be before the end of Deduction Priority ${rule.deductionPriority} (${rule.endDate ? this.formatDate(rule.endDate) : 'open-ended'}).`,
        );
      }
    }
  }

  private resetForm(type: LeaveType | null): void {
    this.form.reset({
      description: type?.description ?? '',
      leaveClassificationId: type?.leaveClassificationId ?? null,
      leaveBaseType: type?.leaveBaseType ?? null,
      includePublicHolidays: type?.includePublicHolidays ?? false,
      balanceUnit: type?.balanceUnit ?? null,
      applicableGenderId: type?.applicableGenderId ?? null,
      maxAccumulation: type?.maxAccumulation ?? null,
      displayBalanceOnPayslip: type?.displayBalanceOnPayslip ?? false,
      cycleStartBasis: type?.cycleStartBasis ?? null,
      cycleStartDate: type?.cycleStartDate ? fromIsoDate(type.cycleStartDate) : null,
      cycleLengthMonths: type?.cycleLengthMonths ?? 12,
      documentRequired: type?.documentRequired ?? false,
      documentRequiredAfterDays: type?.documentRequiredAfterDays ?? null,
      documentRequiredAfterOccurrences: type?.documentRequiredAfterOccurrences ?? null,
      documentOccurrencePeriodWeeks: type?.documentOccurrencePeriodWeeks ?? null,
      allowNegativeBalance: type?.allowNegativeBalance ?? false,
      negativeBalanceLimit: type?.negativeBalanceLimit ?? null,
      allowEncashment: type?.allowEncashment ?? false,
      minEncashment: type?.minEncashment ?? null,
      maxEncashment: type?.maxEncashment ?? null,
      encashOnTermination: type?.encashOnTermination ?? false,
      startDate: type?.startDate ? fromIsoDate(type.startDate) : null,
      endDate: type?.endDate ? fromIsoDate(type.endDate) : null,
    });

    if (this.mode() === 'view') {
      this.form.disable({ emitEvent: false });
      return;
    }
    this.form.enable({ emitEvent: false });
    if (type?.balanceUnitLocked) {
      this.form.controls.balanceUnit.disable({ emitEvent: false });
    }
  }

  private toValues(): LeaveTypeValues {
    const value = this.form.getRawValue();
    return {
      ...value,
      description: value.description.trim(),
      cycleStartDate: value.cycleStartDate ? toIsoDate(value.cycleStartDate) : null,
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      endDate: value.endDate ? toIsoDate(value.endDate) : null,
    };
  }

  private toggleHistory(
    state: WritableSignal<HistoryState>,
    fetch: (id: number) => Observable<HistoryEntry[]>,
  ): void {
    if (state().open) {
      state.set(CLOSED_HISTORY);
      return;
    }
    state.set({ ...CLOSED_HISTORY, open: true });
    this.fetchHistory(state, fetch);
  }

  private fetchHistory(
    state: WritableSignal<HistoryState>,
    fetch: (id: number) => Observable<HistoryEntry[]>,
  ): void {
    const type = this.type();
    if (!type) {
      return;
    }
    state.update((current) => ({ ...current, loading: true, failed: false }));
    fetch(type.id).subscribe({
      next: (entries) => state.set({ open: true, loading: false, failed: false, entries }),
      error: () => state.set({ open: true, loading: false, failed: true, entries: [] }),
    });
  }

  private refreshOpenHistory(): void {
    if (this.typeHistory().open) {
      this.fetchHistory(this.typeHistory, (id) => this.leaveTypes.history(id));
    }
    if (this.ruleHistory().open) {
      this.fetchHistory(this.ruleHistory, (id) => this.leaveTypes.ruleHistory(id));
    }
  }

  private failLoad(): void {
    this.loadFailed.set(true);
    this.loading.set(false);
  }
}
