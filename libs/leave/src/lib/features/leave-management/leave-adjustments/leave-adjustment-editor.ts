import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router } from '@angular/router';
import { Observable, Subject, catchError, concatMap, debounceTime, distinctUntilChanged, from, map, of, switchMap, toArray } from 'rxjs';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, decimalPlaces, failureText, positive, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from '../employee-schemes/cancel-assignment-dialog';
import {
  CaptureContext,
  CaptureEmployeeOption,
  CaptureLeaveType,
  LeaveDocument,
  QueuedDocument,
  RuleBalance,
  STATUS_CLASSES,
  STATUS_LABELS,
  UPLOAD_RULES,
  formatIsoDate,
  formatUnits,
} from '../leave-requests/leave-requests.models';
import {
  ADJUSTMENT_TYPE_LABELS,
  AdjustmentPreview,
  LeaveAdjustment,
  LeaveAdjustmentHistoryItem,
  LeaveAdjustmentType,
  LeaveAdjustmentValues,
  adjustmentStatusLabel,
  signedUnits,
} from './leave-adjustments.models';
import { LeaveAdjustmentsService } from './leave-adjustments.service';

type Field = 'adjustmentType' | 'leaveTypeId' | 'leaveTypeRuleId' | 'units' | 'effectiveDate' | 'reason' | 'manualDocumentNumber';

const LABELS: Record<Field, string> = {
  adjustmentType: 'Adjustment Type',
  leaveTypeId: 'Leave Type',
  leaveTypeRuleId: 'Deduction Priority',
  units: 'Units',
  effectiveDate: 'Effective Date',
  reason: 'Reason',
  manualDocumentNumber: 'Manual Document Number',
};

const LIST_LINK = '/leave/leave-management/adjustments';

/**
 * Leave Management › Leave Adjustments: capture an Opening Balance, an Adjustment (+/-) or an Encashment against one
 * deduction priority of a Leave Type. As the user types, the API checks the rules and shows each priority's balance
 * before and after. Every type is saved as a draft (an Opening Balance needs Capture Opening Balances), then submitted
 * for approval; it changes the balance once finally approved. A submitted adjustment can still be edited until its
 * first approval, and cancelled while pending; an approved one is corrected with a new adjustment. Encashed units are
 * entered as a positive number and sent as a deduction.
 */
@Component({
  selector: 'app-leave-adjustment-editor',
  imports: [DatePipe, ErrorPopup, ReactiveFormsModule, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './leave-adjustment-editor.html',
  styleUrls: ['../leave-requests/leave-form.scss', './leave-adjustments.scss'],
})
export class LeaveAdjustmentEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly adjustments = inject(LeaveAdjustmentsService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly destroyRef = inject(DestroyRef);
  private readonly auth = inject(LeaveAuthService);

  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly statusClasses = STATUS_CLASSES;
  protected readonly typeLabels = ADJUSTMENT_TYPE_LABELS;
  protected readonly date = formatIsoDate;
  protected readonly units = formatUnits;
  protected readonly signed = signedUnits;
  protected readonly statusLabel = adjustmentStatusLabel;

  protected readonly loading = signal(true);
  protected readonly loadFailed = signal<string | null>(null);
  protected readonly saving = signal(false);
  /** A refused save, submit or cancel: shown in a pop-up titled bannerTitle. */
  protected readonly bannerError = signal<string | null>(null);
  protected readonly bannerTitle = signal('Not saved');
  protected readonly conflict = signal(false);

  protected readonly adjustment = signal<LeaveAdjustment | null>(null);
  protected readonly context = signal<CaptureContext | null>(null);
  protected readonly mayCaptureOpeningBalances = signal(false);
  protected readonly employeeId = signal<number | null>(null);

  protected readonly employeeSearch = signal('');
  protected readonly employeeOptions = signal<CaptureEmployeeOption[]>([]);
  private readonly employeeSearches = new Subject<string>();

  protected readonly preview = signal<AdjustmentPreview | null>(null);
  protected readonly previewing = signal(false);

  protected readonly documents = signal<LeaveDocument[]>([]);
  protected readonly uploading = signal(false);
  /** A refused upload or delete of a document: shown in a pop-up titled documentTitle. */
  protected readonly documentError = signal<string | null>(null);
  protected readonly documentTitle = signal('Upload failed');
  protected readonly replacing = signal<LeaveDocument | null>(null);
  protected readonly documentDescription = signal('');
  /** Files chosen on a new adjustment: uploaded straight after it is saved (it needs a document number first). */
  protected readonly queued = signal<QueuedDocument[]>([]);
  protected readonly uploadAccept = UPLOAD_RULES.extensions.join(',');
  protected readonly history = signal<{ open: boolean; loading: boolean; entries: LeaveAdjustmentHistoryItem[] }>({
    open: false,
    loading: false,
    entries: [],
  });

  protected readonly form = this.fb.group({
    adjustmentType: this.fb.control<LeaveAdjustmentType>('Adjustment', Validators.required),
    leaveTypeId: this.fb.control<number | null>(null, Validators.required),
    leaveTypeRuleId: this.fb.control<number | null>(null, Validators.required),
    direction: this.fb.control<'add' | 'deduct'>('add'),
    units: this.fb.control<number | null>(null, [Validators.required, positive, decimalPlaces(2)]),
    effectiveDate: this.fb.control<Date | null>(null, Validators.required),
    reason: ['', [Validators.required, Validators.maxLength(500)]],
    manualDocumentNumber: ['', Validators.maxLength(40)],
  });

  /** New adjustments, drafts, and submitted adjustments before their first approval can be edited. */
  protected readonly editable = computed(() => {
    const saved = this.adjustment();
    return !saved || (saved.actions ? saved.actions.canEdit : saved.status === 'Draft');
  });

  /** What the user may do with the saved adjustment now. */
  protected readonly actions = computed(() => this.adjustment()?.actions ?? null);

  protected readonly selectedKind = signal<LeaveAdjustmentType>('Adjustment');
  protected readonly selectedTypeId = signal<number | null>(null);
  protected readonly selectedRuleId = signal<number | null>(null);
  /** The signed units as entered (encashments and deductions negative), for the balance grid before the API answers. */
  protected readonly enteredUnits = signal<number | null>(null);

  protected readonly selectedType = computed<CaptureLeaveType | null>(
    () => this.context()?.leaveTypes.find((type) => type.id === this.selectedTypeId()) ?? null,
  );

  /** Opening Balance is offered to users holding Capture Opening Balances, on new adjustments. */
  protected readonly kinds = computed<LeaveAdjustmentType[]>(() => {
    const saved = this.adjustment();
    if (saved?.adjustmentType === 'OpeningBalance') {
      return ['OpeningBalance'];
    }
    return !saved && this.mayCaptureOpeningBalances() ? ['OpeningBalance', 'Adjustment', 'Encashment'] : ['Adjustment', 'Encashment'];
  });

  /** The deduction priorities of the Leave Type, first priority first. */
  protected readonly rules = computed<RuleBalance[]>(() =>
    [...(this.preview()?.balances ?? this.selectedType()?.balances ?? [])].sort((a, b) => a.deductionPriority - b.deductionPriority),
  );

  /** Each priority's available balance, the change and the balance after (only the chosen priority changes). */
  protected readonly grid = computed(() => {
    const p = this.preview();
    const ruleId = this.selectedRuleId();
    const change = this.enteredUnits();
    return this.rules().map((rule) => {
      const target = rule.leaveTypeRuleId === ruleId;
      const adjustment = target ? change : null;
      const after = target && p?.targetRuleId === ruleId && p.newBalance !== null ? p.newBalance : rule.available + (adjustment ?? 0);
      return { rule, target, adjustment, after };
    });
  });

  /** Errors of the whole adjustment, and of fields the user cannot change here (the locked opening date). */
  protected readonly recordErrors = signal<string[]>([]);
  protected readonly warnings = computed(() => this.preview()?.warnings ?? []);

  protected readonly encashmentHint = computed(() => {
    const type = this.selectedType();
    if (this.selectedKind() !== 'Encashment' || !type) {
      return null;
    }
    if (!type.allowEncashment) {
      return `${type.description} cannot be encashed (Allow Encashment is off on the Leave Type).`;
    }
    const limits = [
      type.minEncashment !== null ? `at least ${this.units(type.minEncashment, type.balanceUnit)}` : null,
      type.maxEncashment !== null ? `at most ${this.units(type.maxEncashment, type.balanceUnit)}` : null,
    ].filter((part) => part !== null);
    return limits.length ? `Encash ${limits.join(' and ')}, never more than is available.` : 'Never more than is available can be encashed.';
  });

  /** Drafts by their capturer; pending ones (the API checks who). Approved adjustments are never cancelled. */
  protected readonly canCancel = computed(() => {
    const saved = this.adjustment();
    return !!saved && (saved.actions ? saved.actions.canCancel : saved.status === 'Draft' && saved.capturedById === this.auth.user()?.userId);
  });

  constructor() {
    // Files that failed to upload, or a submit that failed, after a new adjustment was saved (see save()).
    const state = this.router.currentNavigation()?.extras.state as { uploadFailures?: string[]; submitError?: string } | undefined;
    const failures = state?.uploadFailures;
    if (failures?.length) {
      this.showDocumentError(
        'Upload failed',
        `The adjustment was saved, but ${failures.join(', ')} could not be uploaded. Please upload ${failures.length === 1 ? 'it' : 'them'} again.`,
      );
    }

    this.employeeSearches
      .pipe(
        debounceTime(250),
        distinctUntilChanged(),
        switchMap((text) => (text.trim().length < 2 ? of([]) : this.adjustments.searchEmployees(text.trim()))),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({ next: (options) => this.employeeOptions.set(options), error: () => this.employeeOptions.set([]) });

    this.form.valueChanges
      .pipe(
        debounceTime(400),
        switchMap(() => {
          const values = this.values();
          const employeeId = this.employeeId();
          this.enteredUnits.set(values.units);
          if (!this.editable() || !employeeId || !values.leaveTypeId || !values.leaveTypeRuleId || values.units === null || !values.effectiveDate) {
            this.preview.set(null);
            this.recordErrors.set([]);
            return of(null);
          }
          this.previewing.set(true);
          return this.adjustments.preview(employeeId, values, this.adjustment()?.id ?? null).pipe(catchError(() => of(null)));
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((preview) => {
        this.previewing.set(false);
        if (preview) {
          this.preview.set(preview);
          this.showServerErrors(preview.errors);
        }
      });

    this.form.controls.adjustmentType.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((kind) => {
      this.selectedKind.set(kind);
      this.applyKind(kind);
    });

    this.form.controls.leaveTypeId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((typeId) => {
      this.selectedTypeId.set(typeId);
      // Deduction priority 1 unless another is chosen.
      const type = this.context()?.leaveTypes.find((t) => t.id === typeId);
      const first = [...(type?.balances ?? [])].sort((a, b) => a.deductionPriority - b.deductionPriority)[0];
      this.form.controls.leaveTypeRuleId.setValue(first?.leaveTypeRuleId ?? null);
    });

    this.form.controls.leaveTypeRuleId.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((ruleId) => this.selectedRuleId.set(ruleId));

    this.load();
    // After load(), which clears the banner.
    if (state?.submitError) {
      this.showError('Not submitted', state.submitError);
    }
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(null);
    this.bannerError.set(null);
    this.conflict.set(false);

    if (!this.id) {
      this.adjustment.set(null);
      this.loading.set(false);
      return;
    }

    this.adjustments.get(this.id).subscribe({
      next: (adjustment) => {
        this.adjustment.set(adjustment);
        this.employeeId.set(adjustment.employeeId);
        this.resetForm(adjustment);
        this.loadContext(adjustment.employeeId);
        this.loadDocuments();
        if (this.history().open) {
          this.fetchHistory();
        }
      },
      error: (error: HttpErrorResponse) => this.failLoad(error),
    });
  }

  protected onEmployeeSearch(event: Event): void {
    const text = (event.target as HTMLInputElement).value;
    this.employeeSearch.set(text);
    this.employeeSearches.next(text);
  }

  protected chooseEmployee(option: CaptureEmployeeOption): void {
    this.employeeOptions.set([]);
    this.employeeSearch.set('');
    this.employeeId.set(option.id);
    this.preview.set(null);
    this.resetForm(null);
    this.loading.set(true);
    this.loadContext(option.id);
  }

  protected changeEmployee(): void {
    this.employeeId.set(null);
    this.context.set(null);
    this.preview.set(null);
    this.resetForm(null);
  }

  protected back(): void {
    void this.router.navigate([LIST_LINK]);
  }

  protected employeeLabel(employee: { id: number; empCode: string | null; fullName: string }): string {
    return `${employee.id} | ${employee.empCode ?? '—'} - ${employee.fullName}`;
  }

  protected amount(value: number): string {
    return value.toFixed(2);
  }

  /** V3 §37 "Negative Leave Allowed": No, Yes, or Yes with the limit. */
  protected negativeAllowed(type: CaptureLeaveType): string {
    if (!type.allowNegativeBalance) {
      return 'No';
    }
    return type.negativeBalanceLimit === null ? 'Yes' : `Yes, to -${this.amount(type.negativeBalanceLimit)}`;
  }

  protected errorFor(field: Field): string | null {
    return controlError(this.form.controls[field], LABELS[field]);
  }

  /**
   * Saves the adjustment. With `submit` (new adjustments only), the new draft is submitted for approval straight away;
   * if that fails, or approval processing is off, it stays a draft and opens with the reason.
   */
  protected save(submit = false): void {
    this.bannerError.set(null);
    const employeeId = this.employeeId();
    if (this.form.invalid || !employeeId) {
      this.form.markAllAsTouched();
      this.showError('Not saved', 'Correct the highlighted fields, then save again.');
      return;
    }

    const values = this.values();
    const saved = this.adjustment();
    const call = saved ? this.adjustments.update(saved.id, saved.version, values) : this.adjustments.create(employeeId, values);

    this.saving.set(true);
    call.subscribe({
      next: (result) => {
        if (!saved) {
          this.uploadQueued(result.id)
            .pipe(
              concatMap((failed) =>
                (submit ? this.submitNew(result) : of({ submitted: null, submitError: null })).pipe(
                  map((outcome) => ({ failed, ...outcome })),
                ),
              ),
            )
            .subscribe(({ failed, submitted, submitError }) => {
              this.saving.set(false);
              const uploaded = this.queued().length - failed.length;
              const withDocuments = uploaded ? ` with ${uploaded} document${uploaded === 1 ? '' : 's'}` : '';
              const what = result.adjustmentType === 'OpeningBalance' ? 'Opening balance' : 'Adjustment';
              this.snackBar.open(
                submitted?.status === 'Approved'
                  ? `${result.documentNumber} was approved automatically${withDocuments}.`
                  : submitted
                    ? `${result.documentNumber} submitted for approval${withDocuments}.`
                    : `${what} saved as draft (${result.documentNumber})${withDocuments}.`,
                'Close',
                { duration: 4000 },
              );
              const state = { uploadFailures: failed.length ? failed : undefined, submitError: submitError ?? undefined };
              void this.router.navigate([LIST_LINK, result.id], {
                replaceUrl: true,
                state: state.uploadFailures || state.submitError ? state : undefined,
              });
            });
          return;
        }
        this.saving.set(false);
        this.snackBar.open('Adjustment updated.', 'Close', { duration: 4000 });
        this.adjustment.set(result);
        this.resetForm(result);
        if (this.history().open) {
          this.fetchHistory();
        }
      },
      error: (error: HttpErrorResponse) => this.saveFailed(error),
    });
  }

  protected cancelAdjustment(): void {
    const saved = this.adjustment();
    if (!saved) {
      return;
    }
    const opening = saved.adjustmentType === 'OpeningBalance';
    const data: CancelAssignmentDialogData = {
      label: `${this.typeLabels[saved.adjustmentType].toLowerCase()} ${saved.documentNumber} (${this.signed(saved.units)})`,
      noun: opening ? 'opening balance' : 'adjustment',
      maxLength: 100,
      requiredMessage: 'Please Complete the Reason for Cancelation.',
    };
    this.dialog
      .open<CancelAssignmentDialog, CancelAssignmentDialogData, string>(CancelAssignmentDialog, { data })
      .afterClosed()
      .subscribe((reason) => {
        if (!reason) {
          return;
        }
        this.saving.set(true);
        this.adjustments.cancel(saved.id, saved.version, reason).subscribe({
          next: (result) => {
            this.saving.set(false);
            this.adjustment.set(result);
            this.resetForm(result);
            this.preview.set(null);
            this.reloadBalances();
            this.snackBar.open(`${data.noun === 'opening balance' ? 'Opening balance' : 'Adjustment'} cancelled.`, 'Close', { duration: 4000 });
          },
          error: (error: HttpErrorResponse) => this.saveFailed(error, 'Not cancelled'),
        });
      });
  }

  protected toggleHistory(): void {
    if (this.history().open) {
      this.history.set({ open: false, loading: false, entries: [] });
      return;
    }
    this.history.set({ open: true, loading: true, entries: [] });
    this.fetchHistory();
  }

  // ---------- Documents ----------

  /** Documents change while the adjustment is editable: a draft, or pending before its first approval. */
  protected canChangeDocuments(): boolean {
    return !!this.adjustment() && this.editable();
  }

  /** A saved draft this user may submit (an Opening Balance also needs Capture Opening Balances). */
  protected readonly canSubmit = computed(() => {
    const saved = this.adjustment();
    return !!saved && !!saved.actions?.canSubmit && (saved.adjustmentType !== 'OpeningBalance' || this.mayCaptureOpeningBalances());
  });

  /**
   * Submits the saved draft (its documents are already attached) for approval. It changes the balance once finally
   * approved; a deduction is held as pending meanwhile. The server refuses a second submission of the same version.
   */
  protected submitAdjustment(): void {
    const saved = this.adjustment();
    if (!saved || this.form.dirty) {
      this.showError('Not submitted', 'Save your changes first, then submit.');
      return;
    }
    confirmAction(this.dialog, {
      title: `Submit ${saved.documentNumber} for approval`,
      message:
        `Submit the ${this.typeLabels[saved.adjustmentType].toLowerCase()} ${saved.documentNumber} (${this.signed(saved.units)})? ` +
        'It changes the balance once approved' + (saved.units < 0 ? '; the days are held as pending meanwhile.' : '.') +
        ' It can still be changed until the first approver acts on it.',
      confirmLabel: 'Submit',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.saving.set(true);
      this.bannerError.set(null);
      this.adjustments.submit(saved.id, saved.version).subscribe({
        next: (result) => {
          this.saving.set(false);
          this.adjustment.set(result);
          this.resetForm(result);
          this.preview.set(null);
          this.reloadBalances();
          this.loadDocuments();
          if (this.history().open) {
            this.fetchHistory();
          }
          this.snackBar.open(
            result.status === 'Approved' ? `${result.documentNumber} was approved automatically.` : `${result.documentNumber} submitted for approval.`,
            'Close',
            { duration: 4000 },
          );
        },
        error: (error: HttpErrorResponse) => this.saveFailed(error, 'Not submitted'),
      });
    });
  }

  /** Submits a just-saved draft; a failure (or processing switched off) leaves it a draft with the reason. */
  private submitNew(draft: LeaveAdjustment): Observable<{ submitted: LeaveAdjustment | null; submitError: string | null }> {
    if (!draft.actions?.canSubmit) {
      return of({
        submitted: null,
        submitError: draft.actions?.processingEnabled === false
          ? 'Approval processing is switched off, so the adjustment was saved as a draft.'
          : 'The adjustment was saved as a draft, but you cannot submit it.',
      });
    }
    return this.adjustments.submit(draft.id, draft.version).pipe(
      map((submitted) => ({ submitted, submitError: null })),
      catchError((error: HttpErrorResponse) =>
        of({ submitted: null, submitError: `The adjustment was saved as a draft, but it could not be submitted: ${failureText(error)}` }),
      ),
    );
  }

  protected documentUrl(document: LeaveDocument): string {
    return this.adjustments.documentUrl(this.adjustment()!.id, document.id);
  }

  protected onDescription(event: Event): void {
    this.documentDescription.set((event.target as HTMLInputElement).value);
  }

  protected startReplace(document: LeaveDocument | null): void {
    this.replacing.set(document);
    this.documentError.set(null);
  }

  protected upload(input: HTMLInputElement): void {
    const file = input.files?.[0];
    const saved = this.adjustment();
    if (!file) {
      return;
    }
    if (!saved) {
      this.queue(file);
      input.value = '';
      return;
    }
    this.uploading.set(true);
    this.documentError.set(null);
    this.adjustments.upload(saved.id, file, this.documentDescription(), this.replacing()?.id ?? null).subscribe({
      next: () => {
        this.uploading.set(false);
        input.value = '';
        this.documentDescription.set('');
        this.replacing.set(null);
        this.loadDocuments();
      },
      error: (error: HttpErrorResponse) => {
        this.uploading.set(false);
        input.value = '';
        const messages = error.error?.errors ? Object.values(error.error.errors as Record<string, string[]>).flat() : [];
        this.showDocumentError('Upload failed', messages.join(' ') || error.error?.title || 'The document could not be uploaded.');
      },
    });
  }

  protected deleteDocument(document: LeaveDocument): void {
    const saved = this.adjustment();
    if (!saved) {
      return;
    }
    this.adjustments.deleteDocument(saved.id, document.id).subscribe({
      next: () => this.loadDocuments(),
      error: (error: HttpErrorResponse) => this.showDocumentError('Not deleted', error.error?.title ?? 'The document could not be deleted.'),
    });
  }

  protected removeQueued(index: number): void {
    this.queued.update((items) => items.filter((_, i) => i !== index));
  }

  protected fileSize(bytes: number): string {
    return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  private queue(file: File): void {
    const extension = file.name.includes('.') ? file.name.slice(file.name.lastIndexOf('.')).toLowerCase() : '';
    if (!UPLOAD_RULES.extensions.includes(extension)) {
      this.showDocumentError('File not added', `Only these file types can be uploaded: ${UPLOAD_RULES.extensions.join(', ')}.`);
      return;
    }
    if (file.size === 0 || file.size > UPLOAD_RULES.maxBytes) {
      this.showDocumentError('File not added', `The file must be between 1 byte and ${UPLOAD_RULES.maxBytes / (1024 * 1024)} MB.`);
      return;
    }
    this.documentError.set(null);
    this.queued.update((items) => [...items, { file, description: this.documentDescription().trim() }]);
    this.documentDescription.set('');
  }

  private uploadQueued(adjustmentId: number): Observable<string[]> {
    const items = this.queued();
    if (!items.length) {
      return of([]);
    }
    return from(items).pipe(
      concatMap((item) =>
        this.adjustments.upload(adjustmentId, item.file, item.description, null).pipe(
          map(() => null),
          catchError(() => of(item.file.name)),
        ),
      ),
      toArray(),
      map((results) => results.filter((name): name is string => name !== null)),
    );
  }

  // ---------- Internals ----------

  private loadContext(employeeId: number): void {
    this.adjustments.context(employeeId).subscribe({
      next: (result) => {
        this.context.set(result.context);
        this.mayCaptureOpeningBalances.set(result.mayCaptureOpeningBalances);
        this.employeeId.set(result.context.employee.id);
        this.selectedTypeId.set(this.form.controls.leaveTypeId.value);
        this.loading.set(false);
        this.applyKind(this.form.controls.adjustmentType.value);
        this.form.updateValueAndValidity();
      },
      error: (error: HttpErrorResponse) => this.failLoad(error),
    });
  }

  /** After a cancellation the posted balances may have changed (a reversed Opening Balance). */
  private reloadBalances(): void {
    const employeeId = this.employeeId();
    if (employeeId) {
      this.adjustments.context(employeeId).subscribe({ next: (result) => this.context.set(result.context), error: () => undefined });
    }
  }

  private loadDocuments(): void {
    const saved = this.adjustment();
    if (!saved) {
      return;
    }
    this.adjustments.documents(saved.id).subscribe({
      next: (documents) => this.documents.set(documents),
      error: () => this.documents.set([]),
    });
  }

  private fetchHistory(): void {
    const saved = this.adjustment();
    if (!saved) {
      return;
    }
    this.adjustments.history(saved.id).subscribe({
      next: (entries) => this.history.set({ open: true, loading: false, entries }),
      error: () => this.history.set({ open: true, loading: false, entries: [] }),
    });
  }

  /** An Opening Balance is dated at the Leave Start Date; other types choose their date. */
  private applyKind(kind: LeaveAdjustmentType): void {
    const date = this.form.controls.effectiveDate;
    const leaveStart = this.context()?.leaveStartDate;
    if (kind === 'OpeningBalance' && leaveStart) {
      date.setValue(fromIsoDate(leaveStart), { emitEvent: false });
      date.disable({ emitEvent: false });
    } else if (this.editable() && date.disabled) {
      date.enable({ emitEvent: false });
    }
    if (kind === 'Encashment') {
      this.form.controls.direction.setValue('deduct', { emitEvent: false });
    }
  }

  private values(): LeaveAdjustmentValues {
    const raw = this.form.getRawValue();
    const negative = raw.adjustmentType === 'Encashment' || raw.direction === 'deduct';
    return {
      adjustmentType: raw.adjustmentType,
      leaveTypeId: raw.leaveTypeId,
      leaveTypeRuleId: raw.leaveTypeRuleId,
      units: raw.units === null || raw.units === undefined ? null : negative ? -Math.abs(raw.units) : Math.abs(raw.units),
      effectiveDate: raw.effectiveDate ? toIsoDate(raw.effectiveDate) : null,
      reason: raw.reason.trim(),
      manualDocumentNumber: raw.manualDocumentNumber.trim(),
    };
  }

  private resetForm(adjustment: LeaveAdjustment | null): void {
    this.form.reset(
      {
        adjustmentType: adjustment?.adjustmentType ?? 'Adjustment',
        leaveTypeId: adjustment?.leaveTypeId ?? null,
        leaveTypeRuleId: adjustment?.leaveTypeRuleId ?? null,
        direction: adjustment && adjustment.units < 0 ? 'deduct' : 'add',
        units: adjustment ? Math.abs(adjustment.units) : null,
        effectiveDate: adjustment ? fromIsoDate(adjustment.effectiveDate) : null,
        reason: adjustment?.reason ?? '',
        manualDocumentNumber: adjustment?.manualDocumentNumber ?? '',
      },
      { emitEvent: false },
    );
    this.selectedKind.set(adjustment?.adjustmentType ?? 'Adjustment');
    this.selectedTypeId.set(adjustment?.leaveTypeId ?? null);
    this.selectedRuleId.set(adjustment?.leaveTypeRuleId ?? null);
    this.enteredUnits.set(adjustment && adjustment.status !== 'Approved' && adjustment.status !== 'Cancelled' ? adjustment.units : null);
    if (this.editable()) {
      this.form.enable({ emitEvent: false });
      this.applyKind(this.form.controls.adjustmentType.value);
    } else {
      this.form.disable({ emitEvent: false });
    }
  }

  private showServerErrors(errors: Record<string, string[]>): void {
    const unplaced = [...(errors[''] ?? [])];
    for (const field of Object.keys(LABELS) as Field[]) {
      const control = this.form.controls[field];
      const messages = errors[field];
      if (messages?.length && control.disabled) {
        unplaced.push(...messages);
      } else if (messages?.length) {
        control.setErrors({ ...(control.errors ?? {}), server: messages[0] });
        control.markAsTouched();
      } else if (control.errors?.['server']) {
        const { server: _server, ...rest } = control.errors;
        control.setErrors(Object.keys(rest).length ? rest : null);
      }
    }
    this.recordErrors.set(unplaced);
  }

  private saveFailed(error: HttpErrorResponse, title = 'Not saved'): void {
    this.saving.set(false);
    const unplaced = applyServerErrors(this.form, error);
    if (error.status === 400 && error.error?.errors) {
      this.showError(title, unplaced.length ? unplaced.join(' ') : 'Correct the highlighted fields, then save again.');
      return;
    }
    this.conflict.set(error.status === 409 || error.status === 404);
    this.showError(title, saveFailureMessage(error, 'adjustment'));
  }

  private showError(title: string, message: string): void {
    this.bannerTitle.set(title);
    this.bannerError.set(message);
  }

  private showDocumentError(title: string, message: string): void {
    this.documentTitle.set(title);
    this.documentError.set(message);
  }

  private failLoad(error: HttpErrorResponse): void {
    this.loadFailed.set(
      error.status === 404 ? 'The adjustment does not exist.' : 'Check that the Platinum Leave API is running, then try again.',
    );
    this.loading.set(false);
  }
}
