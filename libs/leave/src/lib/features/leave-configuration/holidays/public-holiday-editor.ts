import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatRadioModule } from '@angular/material/radio';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { startWith } from 'rxjs';

import { toIsoDate } from '../../../core/dates';
import { controlError, saveFailureMessage, wholeNumber } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { HistoryPanel, HistoryRow } from '../types/history-panel';
import { EndHolidayDialog, EndHolidayDialogData } from './end-holiday-dialog';
import {
  Applies,
  HolidayRule,
  LEAP_DAY_MESSAGE,
  MAX_YEAR,
  MIN_YEAR,
  MONTHS,
  PublicHoliday,
  PublicHolidayHistoryEntry,
  PublicHolidayValues,
  appliesOf,
  daysInMonth,
  firstPastDifference,
  formatIso,
  isLeapYear,
  weekdayOf,
} from './public-holidays.models';
import { PublicHolidaysService } from './public-holidays.service';

type Mode = 'create' | 'view' | 'edit';
type Field = 'description' | 'month' | 'day' | 'yearFrom' | 'yearTo';

interface HistoryState {
  open: boolean;
  loading: boolean;
  failed: boolean;
  entries: HistoryRow[];
}

const CLOSED_HISTORY: HistoryState = { open: false, loading: false, failed: false, entries: [] };

const LABELS: Record<Field, string> = {
  description: 'Description',
  month: 'Month',
  day: 'Day',
  yearFrom: 'Year From',
  yearTo: 'Year To',
};

/**
 * Configuration › Leave › Public Holidays › Add / View / Edit. A holiday applies on its day and month in every year of
 * its range while enabled; holidays are disabled or ended, never deleted. Changes that alter past holiday dates need
 * explicit confirmation; nothing here recalculates leave.
 */
@Component({
  selector: 'app-public-holiday-editor',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    RouterLink,
    MatCheckboxModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatRadioModule,
    HistoryPanel,
  ],
  templateUrl: './public-holiday-editor.html',
  styleUrl: './public-holiday-editor.scss',
})
export class PublicHolidayEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly holidays = inject(PublicHolidaysService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly months = MONTHS;
  protected readonly minYear = MIN_YEAR;
  protected readonly maxYear = MAX_YEAR;
  protected readonly formatIso = formatIso;
  protected readonly weekdayOf = weekdayOf;

  protected readonly mode = signal<Mode>(this.id ? 'view' : 'create');
  protected readonly holiday = signal<PublicHoliday | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly history = signal<HistoryState>(CLOSED_HISTORY);

  protected readonly form = this.fb.group({
    description: ['', [Validators.required, Validators.maxLength(200)]],
    month: this.fb.control<number | null>(null, Validators.required),
    day: this.fb.control<number | null>(null, Validators.required),
    applies: this.fb.control<Applies>('every'),
    yearFrom: this.fb.control<number | null>(null, [
      Validators.required,
      Validators.min(MIN_YEAR),
      Validators.max(MAX_YEAR),
      wholeNumber,
    ]),
    yearTo: this.fb.control<number | null>(null, [
      Validators.min(MIN_YEAR),
      Validators.max(MAX_YEAR),
      wholeNumber,
    ]),
    enabled: true,
  });

  private readonly monthValue = toSignal(
    this.form.controls.month.valueChanges.pipe(startWith(this.form.controls.month.value)),
    { initialValue: null },
  );
  private readonly appliesValue = toSignal(
    this.form.controls.applies.valueChanges.pipe(startWith(this.form.controls.applies.value)),
    { initialValue: 'every' as Applies },
  );

  protected readonly editing = computed(() => this.mode() !== 'view');
  protected readonly days = computed(() =>
    Array.from({ length: daysInMonth(this.monthValue()) }, (_, i) => i + 1),
  );
  protected readonly applies = computed(() => this.appliesValue());
  protected readonly today = computed(() => this.holiday()?.today ?? toIsoDate(new Date()));

  /** A saved recurring holiday can be ended after a chosen year. */
  protected readonly canEnd = computed(() => {
    const saved = this.holiday();
    return (
      !!saved && saved.yearFromValue !== null && saved.yearToValue === MAX_YEAR && !saved.rangeIssue
    );
  });

  /** Values waiting for the user to confirm a change to past holiday dates. */
  private pending: PublicHolidayValues | null = null;

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.bannerError.set(null);
    this.conflict.set(false);
    if (!this.id) {
      this.resetForm(null);
      this.loading.set(false);
      return;
    }

    this.holidays.get(this.id).subscribe({
      next: (holiday) => {
        this.holiday.set(holiday);
        const startInEdit =
          this.route.snapshot.queryParamMap.get('edit') === '1' && this.mode() === 'view';
        this.mode.set(startInEdit ? 'edit' : 'view');
        this.resetForm(holiday);
        this.loading.set(false);
        if (this.history().open) {
          this.fetchHistory();
        }
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected edit(): void {
    this.mode.set('edit');
    this.bannerError.set(null);
    this.resetForm(this.holiday());
  }

  protected cancel(): void {
    if (this.mode() === 'create') {
      void this.router.navigate(['/leave/configuration/leave/holidays']);
      return;
    }
    this.mode.set('view');
    this.bannerError.set(null);
    this.conflict.set(false);
    this.resetForm(this.holiday());
  }

  protected errorFor(field: Field): string | null {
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
    this.confirmAndSave(this.toValues());
  }

  protected endAfterYear(): void {
    const saved = this.holiday();
    if (!saved || saved.yearFromValue === null) {
      return;
    }
    this.dialog
      .open<EndHolidayDialog, EndHolidayDialogData, number>(EndHolidayDialog, {
        data: {
          description: saved.description,
          yearFrom: saved.yearFromValue,
          suggested: Number(saved.today.slice(0, 4)),
        },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((lastYear) => {
        if (lastYear) {
          this.confirmAndSave({ ...this.savedValues(saved), yearTo: lastYear }, null, true);
        }
      });
  }

  protected toggleHistory(): void {
    if (this.history().open) {
      this.history.set(CLOSED_HISTORY);
      return;
    }
    this.history.set({ ...CLOSED_HISTORY, open: true });
    this.fetchHistory();
  }

  protected byUser(name: string | null, userId: number | null): string {
    if (name) {
      return ` by ${name}`;
    }
    return userId !== null ? ` by user ${userId}` : '';
  }

  // ---- save ----

  /**
   * Asks for confirmation before saving. A change that alters past holiday dates (checked here and again by the
   * server, whose message is shown if it disagrees) needs the explicit warning.
   */
  private confirmAndSave(
    values: PublicHolidayValues,
    serverMessage: string | null = null,
    alreadyConfirmed = false,
  ): void {
    const saved = this.holiday();
    const past = serverMessage
      ? null
      : firstPastDifference(
          saved ? this.ruleOf(saved) : null,
          this.valuesRule(values),
          this.today(),
        );

    if (serverMessage || past) {
      confirmAction(this.dialog, {
        title: 'Change past public holidays?',
        message:
          serverMessage ??
          `This changes which past dates are public holidays (for example ${formatIso(past!)}). ` +
            'Historical holiday interpretation may change for anything that reads these dates. ' +
            'Existing leave transactions and balances are not recalculated.',
        confirmLabel: 'Save anyway',
        danger: true,
      }).subscribe((confirmed) => {
        if (confirmed) {
          this.save({ ...values, confirmHistoricalChange: true });
        }
      });
      return;
    }

    if (!saved || alreadyConfirmed) {
      this.save(values);
      return;
    }

    confirmAction(this.dialog, {
      title: 'Update public holiday',
      message: `Save the changes to ${saved.description}? They are recorded with effective date ${formatIso(saved.today)}.`,
      confirmLabel: 'Save changes',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(values);
      }
    });
  }

  private save(values: PublicHolidayValues): void {
    const saved = this.holiday();
    const request = saved
      ? this.holidays.update(saved.id, saved.version, values)
      : this.holidays.create(values);

    this.pending = values;
    this.saving.set(true);
    request.subscribe({
      next: (result) => {
        this.saving.set(false);
        this.pending = null;
        if (!saved) {
          this.snackBar.open('Public Holiday Submitted Successfully.', 'Close', { duration: 4000 });
          void this.router.navigate(['/leave/configuration/leave/holidays', result.id], {
            replaceUrl: true,
          });
          return;
        }
        this.mode.set('view');
        this.holiday.set(result);
        this.conflict.set(false);
        this.resetForm(result);
        if (this.history().open) {
          this.fetchHistory();
        }
        this.snackBar.open('Public Holiday Successfully Updated.', 'Close', { duration: 4000 });
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        this.showError(error);
      },
    });
  }

  private showError(error: HttpErrorResponse): void {
    const fieldErrors = (error.status === 400 ? error.error?.errors : null) as Record<
      string,
      string[]
    > | null;
    if (!fieldErrors) {
      this.conflict.set(error.status === 409 || error.status === 404);
      this.bannerError.set(saveFailureMessage(error, 'public holiday'));
      return;
    }

    // The server found a past-date change the page did not anticipate: ask, then resubmit.
    const confirmation = fieldErrors['confirmHistoricalChange'];
    if (confirmation && Object.keys(fieldErrors).length === 1 && this.pending) {
      this.confirmAndSave(this.pending, confirmation[0]);
      return;
    }

    const banner: string[] = [];
    for (const [key, messages] of Object.entries(fieldErrors)) {
      const control = key && key in LABELS ? this.form.get(key) : null;
      if (control && this.editing()) {
        control.setErrors({ server: messages[0] });
        control.markAsTouched();
      } else {
        banner.push(...messages);
      }
    }
    this.bannerError.set(
      banner.length ? banner.join(' ') : 'Correct the highlighted fields, then submit again.',
    );
  }

  // ---- form helpers ----

  private applyCrossChecks(): void {
    for (const control of Object.values(this.form.controls)) {
      control.updateValueAndValidity({ emitEvent: false });
    }

    const { month, day, applies, yearFrom, yearTo } = this.form.getRawValue();
    if (month !== null && day !== null && day > daysInMonth(month)) {
      this.setMessage(
        this.form.controls.day,
        `Day must be between 1 and ${daysInMonth(month)} for ${MONTHS[month - 1]}.`,
      );
    }
    if (applies === 'range') {
      if (yearTo === null) {
        this.setMessage(this.form.controls.yearTo, 'Year To is required.');
      } else if (yearFrom !== null && yearTo < yearFrom) {
        this.setMessage(this.form.controls.yearTo, 'Year To cannot be before Year From.');
      }
    }
    if (
      month === 2 &&
      day === 29 &&
      yearFrom !== null &&
      this.form.controls.yearFrom.valid &&
      !isLeapYear(yearFrom)
    ) {
      this.setMessage(this.form.controls.yearFrom, LEAP_DAY_MESSAGE);
    }
  }

  private setMessage(control: AbstractControl, message: string): void {
    control.setErrors({ message });
    control.markAsTouched();
  }

  private toValues(): PublicHolidayValues {
    const value = this.form.getRawValue();
    const yearTo =
      value.applies === 'every'
        ? MAX_YEAR
        : value.applies === 'only'
          ? value.yearFrom
          : value.yearTo;
    return {
      description: value.description.trim(),
      month: value.month,
      day: value.day,
      yearFrom: value.yearFrom,
      yearTo,
      enabled: value.enabled,
    };
  }

  private savedValues(saved: PublicHoliday): PublicHolidayValues {
    return {
      description: saved.description,
      month: saved.month,
      day: saved.day,
      yearFrom: saved.yearFromValue,
      yearTo: saved.yearToValue,
      enabled: saved.enabled,
    };
  }

  /** A saved record whose stored years are unusable has never applied. */
  private ruleOf(saved: PublicHoliday): HolidayRule {
    return {
      month: saved.month,
      day: saved.day,
      yearFrom: saved.rangeIssue ? null : saved.yearFromValue,
      yearTo: saved.rangeIssue ? null : saved.yearToValue,
      enabled: saved.enabled,
    };
  }

  private valuesRule(values: PublicHolidayValues): HolidayRule {
    return {
      month: values.month ?? 1,
      day: values.day ?? 1,
      yearFrom: values.yearFrom,
      yearTo: values.yearTo,
      enabled: values.enabled,
    };
  }

  private resetForm(holiday: PublicHoliday | null): void {
    const from = holiday?.yearFromValue ?? null;
    const to = holiday?.yearToValue ?? null;
    this.form.reset({
      description: holiday?.description ?? '',
      month: holiday?.month ?? null,
      day: holiday?.day ?? null,
      applies: holiday ? (holiday.rangeIssue ? 'range' : appliesOf(from, to)) : 'every',
      yearFrom: holiday ? from : Number(this.today().slice(0, 4)),
      yearTo: to === MAX_YEAR ? null : to,
      enabled: holiday?.enabled ?? true,
    });
    if (this.mode() === 'view') {
      this.form.disable();
    } else {
      this.form.enable();
    }
  }

  private fetchHistory(): void {
    const holiday = this.holiday();
    if (!holiday) {
      return;
    }
    this.history.update((state) => ({ ...state, loading: true, failed: false }));
    this.holidays.history(holiday.id).subscribe({
      next: (entries) =>
        this.history.set({
          open: true,
          loading: false,
          failed: false,
          entries: entries.map(toHistoryRow),
        }),
      error: () => this.history.set({ open: true, loading: false, failed: true, entries: [] }),
    });
  }
}

/** Baselines are not changes by a user: label them as V2's observation of the state found. */
export function toHistoryRow(entry: PublicHolidayHistoryEntry): HistoryRow {
  return {
    id: entry.id,
    changeType: entry.changeType,
    effectiveDate: entry.effectiveDate,
    changedBy: entry.changedBy,
    changedByName: entry.changedByName,
    changedDate: entry.changedDate,
    changes: entry.changes,
    note: entry.note,
    changedByLabel: entry.isBaseline
      ? `Not recorded (observed by V2 during ${entry.recordedByName ?? 'user ' + entry.recordedBy}'s save)`
      : null,
  };
}
