import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, Subject, debounceTime, merge, switchMap, catchError, of } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { failureText } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from '../employee-schemes/cancel-assignment-dialog';
import { formatIsoDate } from '../employee-schemes/employee-schemes.models';
import {
  ACTION_LABELS,
  AssignmentType,
  GROUP_LABELS,
  OUTCOME_LABELS,
  SchemeChange,
  SchemeChangeAction,
  SchemeChangeDecisionInput,
  SchemeChangeHistoryEntry,
  SchemeChangeImpact,
  SchemeChangeStart,
  SchemeChangeTypeView,
  SchemeChangeValues,
} from './scheme-changes.models';
import { SchemeChangesService } from './scheme-changes.service';

/** HR's choice for one ending or new Leave Type, as edited on the page. */
interface DecisionState {
  action: SchemeChangeAction | null;
  targetLeaveTypeId: number | null;
  cycleStartDate: string | null;
}

/**
 * Leave Management › Employee Leave Schemes › Change Scheme (employment-change design §4): moves an employee to another
 * scheme or to Not Entitled from an effective date. The impact (continuing, ending and new Leave Types, the balances
 * that will be transferred, forfeited or encashed) is recalculated as the values change. Saved as a draft, then
 * submitted for approval; final approval splits the assignment and, from the effective date, closes the balances.
 */
@Component({
  selector: 'app-scheme-change-page',
  imports: [DatePipe, DecimalPipe, ErrorPopup, ReactiveFormsModule, RouterLink, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './scheme-change-page.html',
  styleUrl: './scheme-change-page.scss',
})
export class SchemeChangePage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly service = inject(SchemeChangesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(NonNullableFormBuilder);

  protected readonly actionLabels = ACTION_LABELS;
  protected readonly outcomeLabels = OUTCOME_LABELS;
  protected readonly groupLabels = GROUP_LABELS;
  protected readonly actions: SchemeChangeAction[] = ['Transfer', 'Forfeit', 'Encash'];

  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly previewing = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);

  protected readonly start = signal<SchemeChangeStart | null>(null);
  protected readonly change = signal<SchemeChange | null>(null);
  protected readonly impact = signal<SchemeChangeImpact | null>(null);
  protected readonly decisions = signal<Record<number, DecisionState>>({});
  protected readonly history = signal<SchemeChangeHistoryEntry[] | null>(null);
  protected readonly dirty = signal(false);

  protected readonly form = this.fb.group({
    toAssignmentType: this.fb.control<AssignmentType>('Scheme'),
    toLeaveSchemeId: this.fb.control<number | null>(null),
    effectiveDate: this.fb.control<Date | null>(null),
    reason: this.fb.control(''),
  });

  /** New, or a draft the user may edit. */
  protected readonly editable = computed(() => {
    const current = this.change();
    return current === null ? this.start()?.openSchemeChangeId == null : current.mayEdit;
  });

  protected readonly employeeId = computed(() => this.change()?.employeeId ?? this.start()?.employeeId ?? null);
  protected readonly employeeName = computed(() => this.change()?.employeeName ?? this.start()?.employeeName ?? '');
  protected readonly empCode = computed(() => this.change()?.empCode ?? this.start()?.empCode ?? null);

  protected readonly eligibleSchemes = computed(() =>
    (this.start()?.schemes ?? []).filter((s) => s.matchesConditionOfService && s.id !== this.impact()?.fromLeaveSchemeId),
  );

  protected readonly groups = computed(() => {
    const types = this.impact()?.types ?? [];
    return {
      ending: types.filter((t) => t.group === 'Ending'),
      added: types.filter((t) => t.group === 'New'),
      continuing: types.filter((t) => t.group === 'Continuing'),
    };
  });

  /** Messages not tied to a field shown on the page (blocking leave, entitlement problems, …). */
  protected readonly generalErrors = computed(() =>
    (this.impact()?.errors ?? []).filter((e) => !['ToLeaveSchemeId', 'EffectiveDate', 'Reason'].includes(e.field) && !e.field.startsWith('Decisions')),
  );

  private readonly refresh$ = new Subject<void>();

  constructor() {
    const id = Number(this.route.snapshot.paramMap.get('id'));
    const employeeId = Number(this.route.snapshot.paramMap.get('employeeId'));
    if (id) {
      this.loadChange(id);
    } else {
      this.loadStart(employeeId);
    }

    this.form.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.dirty.set(true));
    merge(this.form.valueChanges, this.refresh$)
      .pipe(
        debounceTime(300),
        switchMap(() => {
          const employee = this.employeeId();
          if (!employee || !this.editable()) {
            return of(null);
          }
          this.previewing.set(true);
          return this.service.preview(employee, this.values(), this.change()?.id ?? null).pipe(catchError(() => of(null)));
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((impact) => {
        this.previewing.set(false);
        if (impact) {
          this.useImpact(impact);
        }
      });
  }

  // ---- loading ------------------------------------------------------------------------------------------------------

  protected reload(): void {
    const current = this.change();
    if (current) {
      this.loadChange(current.id);
    } else {
      this.loadStart(this.start()?.employeeId ?? Number(this.route.snapshot.paramMap.get('employeeId')));
    }
  }

  private loadStart(employeeId: number): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.start(employeeId).subscribe({
      next: (start) => {
        this.start.set(start);
        this.impact.set(start.impact);
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.loadFailed.set(true);
      },
    });
  }

  private loadChange(id: number): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.get(id).subscribe({
      next: (change) => {
        this.useChange(change);
        this.service.start(change.employeeId).subscribe({ next: (start) => this.start.set(start), error: () => undefined });
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.loadFailed.set(true);
      },
    });
  }

  private useChange(change: SchemeChange): void {
    this.change.set(change);
    this.form.reset(
      {
        toAssignmentType: change.toAssignmentType,
        toLeaveSchemeId: change.toLeaveSchemeId,
        effectiveDate: fromIsoDate(change.effectiveDate),
        reason: change.reason,
      },
      { emitEvent: false },
    );
    if (change.mayEdit) {
      this.form.enable({ emitEvent: false });
    } else {
      this.form.disable({ emitEvent: false });
    }
    this.useImpact(change.impact);
    this.dirty.set(false);
    this.history.set(null);
    this.service.history(change.id).subscribe({ next: (entries) => this.history.set(entries), error: () => this.history.set([]) });
  }

  /** Shows the impact, and starts each row's choice from what the server resolved (a valid choice or the default). */
  private useImpact(impact: SchemeChangeImpact): void {
    this.impact.set(impact);
    const next: Record<number, DecisionState> = {};
    for (const type of impact.types.filter((t) => t.group !== 'Continuing')) {
      const mine = this.decisions()[type.leaveTypeId];
      next[type.leaveTypeId] = mine ?? { action: type.action, targetLeaveTypeId: type.targetLeaveTypeId, cycleStartDate: type.cycleStartDate };
    }
    this.decisions.set(next);
  }

  // ---- editing ------------------------------------------------------------------------------------------------------

  protected setAction(type: SchemeChangeTypeView, event: Event): void {
    const action = (event.target as HTMLSelectElement).value as SchemeChangeAction;
    const target = action === 'Transfer' ? (this.decisions()[type.leaveTypeId]?.targetLeaveTypeId ?? type.transferTargets[0] ?? null) : null;
    this.updateDecision(type.leaveTypeId, { action, targetLeaveTypeId: target });
  }

  protected setTarget(type: SchemeChangeTypeView, event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.updateDecision(type.leaveTypeId, { targetLeaveTypeId: value ? Number(value) : null });
  }

  protected setCycleStart(type: SchemeChangeTypeView, event: Event): void {
    const value = (event.target as HTMLInputElement).value;
    this.updateDecision(type.leaveTypeId, { cycleStartDate: value || null });
  }

  private updateDecision(leaveTypeId: number, change: Partial<DecisionState>): void {
    const current = this.decisions()[leaveTypeId] ?? { action: null, targetLeaveTypeId: null, cycleStartDate: null };
    this.decisions.set({ ...this.decisions(), [leaveTypeId]: { ...current, ...change } });
    this.dirty.set(true);
    this.refresh$.next();
  }

  protected schemeName(id: number | null): string {
    return id === null ? '—' : (this.start()?.schemes.find((s) => s.id === id)?.description ?? `Scheme ${id}`);
  }

  protected unit(type: SchemeChangeTypeView): string {
    return type.balanceUnit === 'Hours' ? 'hours' : 'days';
  }

  protected typeName(id: number): string {
    return this.impact()?.types.find((t) => t.leaveTypeId === id)?.leaveType ?? `Leave Type ${id}`;
  }

  protected decisionOf(type: SchemeChangeTypeView): DecisionState {
    return this.decisions()[type.leaveTypeId] ?? { action: type.action, targetLeaveTypeId: type.targetLeaveTypeId, cycleStartDate: type.cycleStartDate };
  }

  protected errorFor(field: string): string | null {
    return this.impact()?.errors.find((e) => e.field === field)?.message ?? null;
  }

  protected rowError(type: SchemeChangeTypeView): string | null {
    return this.errorFor(`Decisions[${type.leaveTypeId}]`);
  }

  protected isoDate(date: Date | null): string | null {
    return date ? toIsoDate(date) : null;
  }

  protected date(iso: string | null): string {
    return iso ? formatIsoDate(iso) : '—';
  }

  protected total(type: SchemeChangeTypeView): number {
    return type.balances.reduce((sum, b) => sum + b.balance, 0);
  }

  private values(): SchemeChangeValues {
    const raw = this.form.getRawValue();
    const decisions: SchemeChangeDecisionInput[] = Object.entries(this.decisions()).map(([id, d]) => ({
      leaveTypeId: Number(id),
      action: d.action,
      targetLeaveTypeId: d.action === 'Transfer' ? d.targetLeaveTypeId : null,
      cycleStartDate: d.cycleStartDate,
    }));
    return {
      toAssignmentType: raw.toAssignmentType,
      toLeaveSchemeId: raw.toAssignmentType === 'Scheme' ? raw.toLeaveSchemeId : null,
      effectiveDate: this.isoDate(raw.effectiveDate),
      reason: raw.reason.trim() || null,
      decisions,
    };
  }

  // ---- actions ------------------------------------------------------------------------------------------------------

  protected saveDraft(): void {
    this.save(false);
  }

  /** Saves the draft first when it changed, then submits it for approval. */
  protected submit(): void {
    confirmAction(this.dialog, {
      title: 'Submit scheme change',
      message:
        `Submit the change of ${this.employeeName()} for approval? Once it is approved, the current assignment ends the day before ` +
        `${this.date(this.isoDate(this.form.getRawValue().effectiveDate))} and the balances of the Leave Types that end are closed as shown.`,
      confirmLabel: 'Submit for approval',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(true);
      }
    });
  }

  private save(thenSubmit: boolean): void {
    const employeeId = this.employeeId();
    if (!employeeId) {
      return;
    }

    const current = this.change();
    const saved$: Observable<SchemeChange> =
      current === null
        ? this.service.create(employeeId, this.values())
        : this.dirty() || !thenSubmit
          ? this.service.update(current.id, current.version, this.values())
          : of(current);
    this.saving.set(true);
    this.bannerError.set(null);
    saved$
      .pipe(switchMap((change) => (thenSubmit ? this.service.submit(change.id, change.version) : of(change))))
      .subscribe({
        next: (change) => {
          this.saving.set(false);
          this.snackBar.open(thenSubmit ? `${change.documentNumber} submitted for approval.` : `${change.documentNumber} saved as a draft.`, 'OK', { duration: 4000 });
          if (current === null) {
            void this.router.navigate(['/leave/leave-management/scheme-changes', change.id], { replaceUrl: true });
          }
          this.useChange(change);
        },
        error: (error: HttpErrorResponse) => this.failed(error),
      });
  }

  protected cancelChange(): void {
    const current = this.change();
    if (!current) {
      return;
    }

    this.dialog
      .open<CancelAssignmentDialog, CancelAssignmentDialogData, string>(CancelAssignmentDialog, {
        data: { label: `${current.documentNumber} for ${current.employeeName}`, noun: 'scheme change', maxLength: 100 },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((reason) => {
        if (!reason) {
          return;
        }
        this.saving.set(true);
        this.service.cancel(current.id, current.version, reason).subscribe({
          next: (change) => {
            this.saving.set(false);
            this.snackBar.open(`${change.documentNumber} cancelled.`, 'OK', { duration: 4000 });
            this.useChange(change);
          },
          error: (error: HttpErrorResponse) => this.failed(error),
        });
      });
  }

  private failed(error: HttpErrorResponse): void {
    this.saving.set(false);
    this.conflict.set(error.status === 409);
    if (error.status === 400 && error.error?.errors) {
      // Field errors come back in the same shape as the preview's: show them in place.
      const errors = Object.entries(error.error.errors as Record<string, string[]>).flatMap(([field, messages]) =>
        messages.map((message) => ({ field: field.charAt(0).toUpperCase() + field.slice(1), message })),
      );
      const impact = this.impact();
      if (impact) {
        this.impact.set({ ...impact, errors });
      }
      this.bannerError.set('The scheme change was not saved. Correct the problems shown.');
      return;
    }
    this.bannerError.set(failureText(error));
  }
}
