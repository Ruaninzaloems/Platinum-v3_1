import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';

import { toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { HistoryPanel, HistoryRow } from '../types/history-panel';
import { LeaveReason, LeaveReasonTypeOption, LeaveReasonValues } from './leave-reasons.models';
import { LeaveReasonsService } from './leave-reasons.service';

type Mode = 'create' | 'view' | 'edit';
type Field = 'leaveTypeId' | 'description';

interface HistoryState {
  open: boolean;
  loading: boolean;
  failed: boolean;
  entries: HistoryRow[];
}

const CLOSED_HISTORY: HistoryState = { open: false, loading: false, failed: false, entries: [] };

const LABELS: Record<Field, string> = { leaveTypeId: 'Leave Type', description: 'Description' };

/**
 * Configuration › Leave › Reasons for Leave › Add / View / Edit. The Leave Type is chosen on creation (only Leave Types
 * that have not ended) and is fixed afterwards. Reasons are disabled, never deleted.
 */
@Component({
  selector: 'app-leave-reason-editor',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    RouterLink,
    MatCheckboxModule,
    MatIconModule,
    MatProgressSpinnerModule,
    HistoryPanel,
  ],
  templateUrl: './leave-reason-editor.html',
  styleUrl: '../schemes/leave-scheme-editor.scss',
})
export class LeaveReasonEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly reasons = inject(LeaveReasonsService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly mode = signal<Mode>(this.id ? 'view' : 'create');
  protected readonly reason = signal<LeaveReason | null>(null);
  protected readonly leaveTypes = signal<LeaveReasonTypeOption[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly history = signal<HistoryState>(CLOSED_HISTORY);

  protected readonly form = this.fb.group({
    leaveTypeId: this.fb.control<number | null>(null, Validators.required),
    description: ['', [Validators.required, Validators.maxLength(200)]],
    enabled: true,
  });

  protected readonly editing = computed(() => this.mode() !== 'view');
  protected readonly today = computed(() => this.reason()?.today ?? toIsoDate(new Date()));

  /** New reasons can only be added to Leave Types that have not ended. */
  protected readonly selectableTypes = computed(() =>
    this.leaveTypes().filter((type) => !type.ended),
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.bannerError.set(null);
    this.conflict.set(false);

    if (!this.id) {
      this.reasons.leaveTypes().subscribe({
        next: (types) => {
          this.leaveTypes.set(types);
          this.resetForm(null);
          this.loading.set(false);
        },
        error: () => this.failLoad(),
      });
      return;
    }

    forkJoin({ types: this.reasons.leaveTypes(), reason: this.reasons.get(this.id) }).subscribe({
      next: ({ types, reason }) => {
        this.leaveTypes.set(types);
        this.reason.set(reason);
        const startInEdit =
          this.route.snapshot.queryParamMap.get('edit') === '1' && this.mode() === 'view';
        this.mode.set(startInEdit ? 'edit' : 'view');
        this.resetForm(reason);
        this.loading.set(false);
        if (this.history().open) {
          this.fetchHistory();
        }
      },
      error: () => this.failLoad(),
    });
  }

  protected edit(): void {
    this.mode.set('edit');
    this.bannerError.set(null);
    this.resetForm(this.reason());
  }

  protected cancel(): void {
    if (this.mode() === 'create') {
      void this.router.navigate(['/leave/configuration/leave/reasons']);
      return;
    }
    this.mode.set('view');
    this.bannerError.set(null);
    this.conflict.set(false);
    this.resetForm(this.reason());
  }

  protected errorFor(field: Field): string | null {
    return controlError(this.form.controls[field], LABELS[field]);
  }

  protected submit(): void {
    this.bannerError.set(null);
    this.form.controls.description.setValue(this.form.controls.description.value.trim());
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const values = this.form.getRawValue() as LeaveReasonValues;
    const saved = this.reason();
    if (!saved) {
      this.save(values);
      return;
    }

    confirmAction(this.dialog, {
      title: 'Update reason for leave',
      message: `Save the changes to ${saved.description}? They are recorded with effective date ${this.formatDate(saved.today)}.`,
      confirmLabel: 'Save changes',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(values);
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

  protected formatDate(iso: string): string {
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }

  private save(values: LeaveReasonValues): void {
    const saved = this.reason();
    const request = saved
      ? this.reasons.update(saved.id, saved.version, values)
      : this.reasons.create(values);

    this.saving.set(true);
    request.subscribe({
      next: (result) => {
        this.saving.set(false);
        if (!saved) {
          this.snackBar.open('Reason for Leave Submitted Successfully.', 'Close', {
            duration: 4000,
          });
          void this.router.navigate(['/leave/configuration/leave/reasons', result.id], {
            replaceUrl: true,
          });
          return;
        }
        this.mode.set('view');
        this.reason.set(result);
        this.conflict.set(false);
        this.resetForm(result);
        if (this.history().open) {
          this.fetchHistory();
        }
        this.snackBar.open('Reason for Leave Successfully Updated.', 'Close', { duration: 4000 });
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
        this.bannerError.set(saveFailureMessage(error, 'reason'));
      },
    });
  }

  private resetForm(reason: LeaveReason | null): void {
    this.form.reset({
      leaveTypeId: reason?.leaveTypeId ?? null,
      description: reason?.description ?? '',
      enabled: reason?.enabled ?? true,
    });
    if (this.mode() === 'view') {
      this.form.disable();
      return;
    }
    this.form.enable();
    if (reason) {
      // The Leave Type is fixed after creation.
      this.form.controls.leaveTypeId.disable();
    }
  }

  private fetchHistory(): void {
    const reason = this.reason();
    if (!reason) {
      return;
    }
    this.history.update((state) => ({ ...state, loading: true, failed: false }));
    this.reasons.history(reason.id).subscribe({
      next: (entries) => this.history.set({ open: true, loading: false, failed: false, entries }),
      error: () => this.history.set({ open: true, loading: false, failed: true, entries: [] }),
    });
  }

  private failLoad(): void {
    this.loadFailed.set(true);
    this.loading.set(false);
  }
}
