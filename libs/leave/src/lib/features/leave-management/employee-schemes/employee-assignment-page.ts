import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatRadioModule } from '@angular/material/radio';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, forkJoin, map, startWith } from 'rxjs';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { Permission } from '../../../core/auth/permissions';
import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { withImpactConfirmation } from '../../../shared/extras-impact';
import { HistoryPanel, HistoryRow } from '../../leave-configuration/types/history-panel';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from './cancel-assignment-dialog';
import { EmployeeBalancesTab } from './employee-balances-tab';
import { EmployeeBanner } from './employee-banner';
import { CycleStartsSection } from './cycle-starts-section';
import { ExtraLeaveTypesSection } from './extra-leave-types-section';
import {
  AssignmentRow,
  AssignmentType,
  AssignmentValues,
  EmployeeAssignmentDetail,
} from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';
import { SchemeAssignmentCard } from './scheme-assignment-card';

type Editor = { kind: 'create' } | { kind: 'correct'; row: AssignmentRow } | null;

interface HistoryState {
  open: boolean;
  loading: boolean;
  failed: boolean;
  entries: HistoryRow[];
}

const CLOSED_HISTORY: HistoryState = { open: false, loading: false, failed: false, entries: [] };

const LABELS: Record<string, string> = {
  leaveSchemeId: 'Leave Scheme',
  startDate: 'Start Date',
  endDate: 'End Date',
  reason: 'Reason',
  changeReason: 'Reason for the change',
};

/**
 * Leave Management › Employee Leave Schemes › employee: current Payroll values (read-only), the V2 state, every
 * assignment row and, on the pre-engine path, adding, correcting and cancelling assignments.
 */
@Component({
  selector: 'app-employee-assignment-page',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    RouterLink,
    MatDatepickerModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatRadioModule,
    HistoryPanel,
    EmployeeBanner,
    SchemeAssignmentCard,
    ExtraLeaveTypesSection,
    CycleStartsSection,
    EmployeeBalancesTab,
  ],
  templateUrl: './employee-assignment-page.html',
  styleUrl: './employee-assignment-page.scss',
})
export class EmployeeAssignmentPage {
  private readonly route = inject(ActivatedRoute);
  private readonly service = inject(EmployeeSchemesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly auth = inject(LeaveAuthService);

  /** The user may change the employee's scheme through a scheme change (Scheme Changes, 3315). */
  protected readonly mayChangeScheme = computed(() => this.auth.permissions().has(Permission.SchemeChanges));

  protected readonly employeeId = Number(this.route.snapshot.paramMap.get('id'));
  /** Scheme Assignment, or Leave Balances (loaded when first shown). */
  protected readonly tab = signal<'assignment' | 'balances'>('assignment');

  protected readonly detail = signal<EmployeeAssignmentDetail | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly editor = signal<Editor>(null);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly history = signal<HistoryState>(CLOSED_HISTORY);

  protected readonly form = this.fb.group({
    assignmentType: this.fb.control<AssignmentType>('Scheme'),
    leaveSchemeId: this.fb.control<number | null>(null),
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null),
    reason: ['', Validators.maxLength(500)],
    changeReason: ['', Validators.maxLength(500)],
  });

  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(
      map(() => this.form.getRawValue()),
      startWith(this.form.getRawValue()),
    ),
    { initialValue: this.form.getRawValue() },
  );

  /** Only schemes for the employee's current Condition of Service may be chosen (no override). */
  protected readonly eligibleSchemes = computed(() =>
    (this.detail()?.schemes ?? []).filter((scheme) => scheme.matchesConditionOfService),
  );

  protected readonly isScheme = computed(() => this.formValue().assignmentType === 'Scheme');

  /** Mirrors the server: only a Not Entitled decision needs a reason. */
  protected readonly reasonRequired = computed(
    () => this.formValue().assignmentType === 'NotEntitled',
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.conflict.set(false);
    this.bannerError.set(null);
    this.service.detail(this.employeeId).subscribe({
      next: (detail) => {
        this.detail.set(detail);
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

  protected startCreate(): void {
    this.bannerError.set(null);
    this.form.reset({
      assignmentType: 'Scheme',
      leaveSchemeId: null,
      startDate: null,
      endDate: null,
      reason: '',
      changeReason: '',
    });
    this.form.controls.assignmentType.enable();
    this.editor.set({ kind: 'create' });
  }

  protected startCorrect(row: AssignmentRow): void {
    this.bannerError.set(null);
    this.form.reset({
      assignmentType: row.assignmentType,
      leaveSchemeId: row.leaveSchemeId,
      startDate: fromIsoDate(row.startDate),
      endDate: row.endDate ? fromIsoDate(row.endDate) : null,
      reason: row.reason ?? '',
      changeReason: '',
    });
    this.form.controls.assignmentType.disable(); // the type is fixed; cancel and add a new one instead
    this.editor.set({ kind: 'correct', row });
  }

  protected closeEditor(): void {
    this.editor.set(null);
    this.bannerError.set(null);
  }

  protected errorFor(field: keyof typeof LABELS): string | null {
    const control = this.form.get(field);
    return control ? controlError(control, LABELS[field]) : null;
  }

  protected submit(): void {
    const editor = this.editor();
    if (!editor) {
      return;
    }
    this.bannerError.set(null);
    if (!this.applyChecks()) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const value = this.form.getRawValue();
    const values: AssignmentValues = {
      assignmentType: value.assignmentType,
      leaveSchemeId: value.assignmentType === 'Scheme' ? value.leaveSchemeId : null,
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      endDate: value.endDate ? toIsoDate(value.endDate) : null,
      reason: value.reason.trim() || null,
    };

    if (editor.kind === 'create') {
      this.save(this.service.create(this.employeeId, values), 'Assignment Saved Successfully.');
      return;
    }

    confirmAction(this.dialog, {
      title: 'Correct assignment',
      message: `Save the correction to this assignment? It is recorded in the history with your reason and effective date ${this.formatDate(this.detail()!.today)}.`,
      confirmLabel: 'Save correction',
    }).subscribe((confirmed) => {
      if (confirmed) {
        // A scheme change can supersede additional Leave Types (or end what superseded them): preview and confirm.
        this.save(
          withImpactConfirmation(this.dialog, (confirmation) =>
            this.service.correct(this.employeeId, editor.row.id, {
              ...values,
              version: editor.row.version,
              changeReason: value.changeReason.trim(),
              confirmation,
            }),
          ),
          'Assignment Corrected Successfully.',
        );
      }
    });
  }

  protected cancelAssignment(row: AssignmentRow): void {
    this.dialog
      .open<CancelAssignmentDialog, CancelAssignmentDialogData, string>(CancelAssignmentDialog, {
        data: { label: this.describe(row) },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((reason) => {
        if (reason) {
          this.save(
            this.service.cancel(this.employeeId, row.id, row.version, reason),
            'Assignment Cancelled.',
          );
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

  protected describe(row: AssignmentRow): string {
    const what =
      row.assignmentType === 'NotEntitled'
        ? 'Not Entitled'
        : (row.leaveScheme ?? `Scheme ${row.leaveSchemeId}`);
    return `${what} ${this.period(row.startDate, row.endDate)}`;
  }

  protected period(start: string, end: string | null): string {
    return end
      ? `${this.formatDate(start)} – ${this.formatDate(end)}`
      : `from ${this.formatDate(start)}`;
  }

  protected formatDate(iso: string): string {
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }

  protected statusClass(row: AssignmentRow): string {
    return row.status === 'Active' ? 'status-active' : 'status-cancelled';
  }

  /** A change saved by the additional Leave Types section: show the refreshed employee. */
  protected applyDetail(detail: EmployeeAssignmentDetail): void {
    this.detail.set(detail);
    if (this.history().open) {
      this.fetchHistory();
    }
  }

  private save(request: Observable<EmployeeAssignmentDetail>, message: string): void {
    this.saving.set(true);
    request.subscribe({
      complete: () => this.saving.set(false),
      next: (detail) => {
        this.saving.set(false);
        this.detail.set(detail);
        this.editor.set(null);
        this.conflict.set(false);
        if (this.history().open) {
          this.fetchHistory();
        }
        this.snackBar.open(message, 'Close', { duration: 4000 });
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        const unplaced = applyServerErrors(this.form, error);
        if (error.status === 400 && error.error?.errors) {
          this.bannerError.set(
            unplaced.length
              ? unplaced.join(' ')
              : 'Correct the highlighted fields, then submit again.',
          );
          return;
        }
        this.conflict.set(error.status === 409 || error.status === 404);
        this.bannerError.set(saveFailureMessage(error, 'assignment'));
      },
    });
  }

  /** Client-side mirror of the server's shape checks; the server re-validates everything. */
  private applyChecks(): boolean {
    for (const control of Object.values(this.form.controls)) {
      control.updateValueAndValidity({ emitEvent: false });
    }
    const value = this.form.getRawValue();
    let valid = this.form.valid;
    if (value.assignmentType === 'Scheme' && value.leaveSchemeId === null) {
      this.form.controls.leaveSchemeId.setErrors({ required: true });
      valid = false;
    }
    if (value.startDate && value.endDate && value.endDate < value.startDate) {
      this.form.controls.endDate.setErrors({ message: 'End Date cannot be before Start Date.' });
      valid = false;
    }
    if (this.reasonRequired() && !value.reason.trim()) {
      this.form.controls.reason.setErrors({ required: true });
      valid = false;
    }
    if (this.editor()?.kind === 'correct' && !value.changeReason.trim()) {
      this.form.controls.changeReason.setErrors({ required: true });
      valid = false;
    }
    return valid;
  }

  private fetchHistory(): void {
    this.history.update((state) => ({ ...state, loading: true, failed: false }));
    forkJoin({
      assignments: this.service.history(this.employeeId),
      extras: this.service.extraHistory(this.employeeId),
    }).subscribe({
      next: ({ assignments, extras }) =>
        this.history.set({
          open: true,
          loading: false,
          failed: false,
          entries: [
            ...assignments.map((entry) => ({
              key: `a${entry.id}`,
              changeType: entry.changeType,
              effectiveDate: entry.effectiveDate,
              changedBy: entry.changedBy,
              changedByName: entry.changedByName,
              changedDate: entry.changedDate,
              subject: `Assignment ${entry.assignmentId}`,
              note: entry.changeReason ? `Reason: ${entry.changeReason}` : null,
              changes: entry.changes,
            })),
            ...extras.map((entry) => ({
              key: `x${entry.id}`,
              changeType: entry.changeType,
              effectiveDate: entry.effectiveDate,
              changedBy: entry.changedBy,
              changedByName: entry.changedByName,
              changedDate: entry.changedDate,
              subject: entry.subject,
              note: entry.changeReason ? `Reason: ${entry.changeReason}` : null,
              changes: entry.changes,
            })),
          ].sort(
            (a, b) => b.changedDate.localeCompare(a.changedDate) || b.key.localeCompare(a.key),
          ),
        }),
      error: () => this.history.set({ open: true, loading: false, failed: true, entries: [] }),
    });
  }
}
