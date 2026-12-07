import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatSnackBar } from '@angular/material/snack-bar';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { Permission } from '../../../core/auth/permissions';
import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { ErrorPopup } from '../../../shared/error-popup';
import { LegacyConversionService } from '../legacy-conversion/legacy-conversion.service';
import { LeaveSetup, LeaveSetupService, LeaveSetupSettings } from './leave-setup.service';

const MAX_DAYS = 999;

const LABELS = {
  enableLeave: 'Enable Leave Module',
  leaveStartDate: 'Leave Start Date',
  sendEmailNotifications: 'Send Email Notifications to Employees',
  sendSmsNotifications: 'Send SMS Notifications to Employees',
  approvalReminderAfterDays: 'Approval Reminder After',
  approvalReminderRepeatDays: 'Reminder Interval',
  escalationDurationDays: 'Escalation Duration',
  notificationForfeitLeaveDays: 'Notification Forfeit Leave',
  priorFinancialYearProcessingMonths: 'Prior Financial Year Processing',
  allowPermissionMaintenance: 'Allow Leave permissions to be maintained in Platinum Leave',
} as const;

type FieldName = keyof typeof LABELS;

function wholeNumber(control: AbstractControl): ValidationErrors | null {
  const value = control.value as number | null;
  return value === null || Number.isInteger(value) ? null : { wholeNumber: true };
}

const DAYS_VALIDATORS = [wholeNumber, Validators.min(0), Validators.max(MAX_DAYS)];

/** Configuration › Leave › Setup (V3 Business Rules A1). */
@Component({
  selector: 'app-leave-setup',
  imports: [
    ReactiveFormsModule,
    DatePipe,
    ErrorPopup,
    MatCheckboxModule,
    MatDatepickerModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatSlideToggleModule,
  ],
  templateUrl: './leave-setup.html',
  styleUrl: './leave-setup.scss',
})
export class LeaveSetupPage {
  private readonly leaveSetup = inject(LeaveSetupService);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly auth = inject(LeaveAuthService);
  private readonly conversion = inject(LegacyConversionService);

  protected readonly labels = LABELS;
  protected readonly maxDays = MAX_DAYS;
  protected readonly priorFinancialYearOptions = [
    { months: 0, label: 'Not Allowed' },
    { months: 1, label: '1 Month' },
    { months: 2, label: '2 Months' },
  ];

  protected readonly form = this.fb.group({
    enableLeave: false,
    leaveStartDate: this.fb.control<Date | null>(null),
    sendEmailNotifications: false,
    sendSmsNotifications: false,
    approvalReminderAfterDays: this.fb.control<number | null>(null, DAYS_VALIDATORS),
    approvalReminderRepeatDays: this.fb.control<number | null>(null, DAYS_VALIDATORS),
    escalationDurationDays: this.fb.control<number | null>(0, [
      Validators.required,
      ...DAYS_VALIDATORS,
    ]),
    notificationForfeitLeaveDays: this.fb.control<number | null>(null, DAYS_VALIDATORS),
    priorFinancialYearProcessingMonths: [0, Validators.required],
    allowPermissionMaintenance: false,
  });

  protected readonly setup = signal<LeaveSetup | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly saveError = signal<string | null>(null);

  constructor() {
    // Leave Start Date is mandatory only while the module is enabled.
    this.form.controls.enableLeave.valueChanges.pipe(takeUntilDestroyed()).subscribe((enabled) => {
      const startDate = this.form.controls.leaveStartDate;
      startDate.setValidators(enabled ? Validators.required : null);
      startDate.updateValueAndValidity();
    });

    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.leaveSetup.get().subscribe({
      next: (setup) => {
        this.showSaved(setup);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected save(): void {
    this.saveError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.saving.set(true);
    this.leaveSetup.save(this.toSettings()).subscribe({
      next: (setup) => {
        this.showSaved(setup);
        this.saving.set(false);
        this.snackBar.open('Leave Setup Submitted Successfully.', 'Close', { duration: 4000 });
        // The Permissions tab follows the Leave Permissions setting: pick up the new permissions.
        this.auth.refresh().subscribe({ error: () => undefined });
        // Enabling leave with a start date makes the one-off legacy conversion available.
        const permissions = this.auth.permissions();
        if (permissions.has(Permission.LeaveTypes) && permissions.has(Permission.LeaveSchemes)) {
          this.conversion.refreshAvailability();
        }
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        this.showSaveErrors(error);
      },
    });
  }

  /** " by Name" for the audit footer; falls back to the User_ID, or nothing when the user is unknown. */
  protected byUser(name: string | null, userId: number | null): string {
    if (name) {
      return ` by ${name}`;
    }
    return userId ? ` by user ${userId}` : '';
  }

  protected discard(): void {
    const setup = this.setup();
    if (setup) {
      this.showSaved(setup);
    }
  }

  protected errorFor(field: FieldName): string | null {
    const control = this.form.controls[field];
    if (!control.invalid || !control.touched) {
      return null;
    }

    const errors = control.errors ?? {};
    if (errors['server']) {
      return errors['server'] as string;
    }
    if (errors['matDatepickerParse']) {
      return 'Enter a valid date (dd/mm/yyyy).';
    }
    if (errors['required']) {
      return field === 'leaveStartDate'
        ? 'Leave Start Date is required when leave is enabled.'
        : `${LABELS[field]} is required.`;
    }
    return `${LABELS[field]} must be a whole number between 0 and ${MAX_DAYS} days.`;
  }

  private showSaved(setup: LeaveSetup): void {
    this.setup.set(setup);
    this.saveError.set(null);
    this.form.reset({
      enableLeave: setup.enableLeave,
      leaveStartDate: setup.leaveStartDate ? fromIsoDate(setup.leaveStartDate) : null,
      sendEmailNotifications: setup.sendEmailNotifications,
      sendSmsNotifications: setup.sendSmsNotifications,
      approvalReminderAfterDays: setup.approvalReminderAfterDays,
      approvalReminderRepeatDays: setup.approvalReminderRepeatDays,
      escalationDurationDays: setup.escalationDurationDays,
      notificationForfeitLeaveDays: setup.notificationForfeitLeaveDays,
      priorFinancialYearProcessingMonths: setup.priorFinancialYearProcessingMonths,
      allowPermissionMaintenance: setup.allowPermissionMaintenance,
    });
  }

  private toSettings(): LeaveSetupSettings {
    const value = this.form.getRawValue();
    return {
      ...value,
      leaveStartDate: value.leaveStartDate ? toIsoDate(value.leaveStartDate) : null,
      escalationDurationDays: value.escalationDurationDays ?? 0,
      // The Master Approver is chosen under Leave Approvals; keep the saved one.
      masterApproverPositionId: this.setup()?.masterApproverPositionId ?? null,
    };
  }

  /** Puts API validation messages on their fields; anything else goes in the banner. */
  private showSaveErrors(error: HttpErrorResponse): void {
    const fieldErrors = (error.status === 400 ? error.error?.errors : null) as Record<
      string,
      string[]
    > | null;
    if (!fieldErrors) {
      this.saveError.set('The leave setup could not be saved. Please try again.');
      return;
    }

    const unplaced: string[] = [];
    for (const [field, messages] of Object.entries(fieldErrors)) {
      const control = this.form.get(field);
      if (control) {
        control.setErrors({ server: messages[0] });
        control.markAsTouched();
      } else {
        unplaced.push(...messages);
      }
    }
    if (unplaced.length) {
      this.saveError.set(unplaced.join(' '));
    }
  }
}
