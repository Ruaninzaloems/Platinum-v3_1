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
import { MatTooltipModule } from '@angular/material/tooltip';
import { ActivatedRoute, Router } from '@angular/router';
import { Observable, Subject, catchError, concatMap, debounceTime, distinctUntilChanged, from, map, of, switchMap, toArray } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { applyServerErrors, controlError, failureText, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { CancelAssignmentDialog, CancelAssignmentDialogData } from '../employee-schemes/cancel-assignment-dialog';
import {
  CaptureContext,
  CaptureEmployeeOption,
  CaptureLeaveType,
  CaptureMode,
  CapturePreview,
  DOCUMENT_MISSING_MESSAGE,
  EXCLUSION_LABELS,
  LeaveDocument,
  LeaveRequest,
  LeaveRequestHistoryItem,
  LeaveRequestValues,
  QueuedDocument,
  RuleBalance,
  STATUS_CLASSES,
  STATUS_LABELS,
  UPLOAD_RULES,
  formatIsoDate,
  formatUnits,
} from './leave-requests.models';
import { LeaveRequestsService } from './leave-requests.service';

type Field = 'leaveTypeId' | 'startDate' | 'endDate' | 'leaveReasonId' | 'manualDocumentNumber' | 'notes';

const LABELS: Record<Field, string> = {
  leaveTypeId: 'Leave Type',
  startDate: 'Start Date',
  endDate: 'End Date',
  leaveReasonId: 'Reason for Leave',
  manualDocumentNumber: 'Manual Document Number',
  notes: 'Notes',
};

const DAY_NAMES = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
/**
 * Capture Leave (HR) and Request Leave (Self-Service): one page for both (route `data.mode`). As the user types, the
 * API works out the leave days from the employee's shifts, public holidays and the Leave Type rules, splits them over
 * the deduction priorities and reports every problem; only errors block saving a draft. A new request is saved and submitted for
 * approval in one step (Submit for Approval), or kept as a draft (Save Draft) to submit later.
 */
@Component({
  selector: 'app-leave-request-editor',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    MatDatepickerModule,
    MatIconModule,
    MatProgressSpinnerModule,
    MatTooltipModule,
  ],
  templateUrl: './leave-request-editor.html',
  styleUrls: ['./leave-form.scss', './leave-request-editor.scss'],
})
export class LeaveRequestEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly requests = inject(LeaveRequestsService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly mode = (this.route.snapshot.data['mode'] as CaptureMode) ?? 'hr';
  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly statusClasses = STATUS_CLASSES;
  protected readonly exclusionLabels = EXCLUSION_LABELS;
  protected readonly date = formatIsoDate;
  protected readonly units = formatUnits;
  protected readonly listLink = this.mode === 'hr' ? '/leave/leave-management/capture' : '/leave/leave-management/my-leave';
  protected readonly pageTitle = this.mode === 'hr' ? 'Capture Leave (HR)' : 'Request Leave (Self-Service)';

  protected readonly loading = signal(true);
  protected readonly loadFailed = signal<string | null>(null);
  protected readonly saving = signal(false);
  /** A refused save, submit or cancel: shown in a pop-up titled bannerTitle. */
  protected readonly bannerError = signal<string | null>(null);
  protected readonly bannerTitle = signal('Not saved');
  protected readonly conflict = signal(false);

  protected readonly request = signal<LeaveRequest | null>(null);
  protected readonly context = signal<CaptureContext | null>(null);
  protected readonly employeeId = signal<number | null>(null);

  protected readonly employeeSearch = signal('');
  protected readonly employeeOptions = signal<CaptureEmployeeOption[]>([]);
  private readonly employeeSearches = new Subject<string>();

  protected readonly preview = signal<CapturePreview | null>(null);
  protected readonly previewing = signal(false);
  protected readonly showDays = signal(true);

  protected readonly documents = signal<LeaveDocument[]>([]);
  protected readonly uploading = signal(false);
  /** A refused upload or delete of a document: shown in a pop-up titled documentTitle. */
  protected readonly documentError = signal<string | null>(null);
  protected readonly documentTitle = signal('Upload failed');
  protected readonly replacing = signal<LeaveDocument | null>(null);
  protected readonly documentDescription = signal('');
  /** The self-service description taken from the Leave Type (see the Leave Type subscription). */
  private autoDescription = '';
  /** Files chosen on a new request: uploaded straight after the draft is saved (it needs a document number first). */
  protected readonly queued = signal<QueuedDocument[]>([]);
  protected readonly uploadAccept = UPLOAD_RULES.extensions.join(',');
  protected readonly history = signal<{ open: boolean; loading: boolean; entries: LeaveRequestHistoryItem[] }>({
    open: false,
    loading: false,
    entries: [],
  });

  protected readonly form = this.fb.group({
    leaveTypeId: this.fb.control<number | null>(null, Validators.required),
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null, Validators.required),
    firstDayIsHalfDay: false,
    lastDayIsHalfDay: false,
    leaveReasonId: this.fb.control<number | null>(null),
    manualDocumentNumber: ['', Validators.maxLength(40)],
    notes: ['', Validators.maxLength(1000)],
  });

  /** New requests, drafts, and submitted requests before their first approval can be edited. */
  protected readonly editable = computed(() => {
    const saved = this.request();
    return !saved || (saved.actions ? saved.actions.canEdit : saved.status === 'Draft');
  });

  /** What the user may do with the saved request now. */
  protected readonly actions = computed(() => this.request()?.actions ?? null);

  protected readonly selectedTypeId = signal<number | null>(null);

  protected readonly selectedType = computed<CaptureLeaveType | null>(
    () => this.context()?.leaveTypes.find((type) => type.id === this.selectedTypeId()) ?? null,
  );

  /** The latest calculated balances, or the context's when nothing has been calculated yet. */
  protected readonly balances = computed<RuleBalance[]>(
    () => this.preview()?.balances ?? this.selectedType()?.balances ?? [],
  );

  /** Units of this request taken from each rule, from the calculated split. */
  protected readonly requestedByRule = computed(() => {
    const totals = new Map<number, number>();
    for (const allocation of this.preview()?.allocations ?? []) {
      totals.set(allocation.leaveTypeRuleId, (totals.get(allocation.leaveTypeRuleId) ?? 0) + allocation.units);
    }
    return totals;
  });

  protected readonly recordErrors = computed(() => this.preview()?.errors[''] ?? []);

  /** Warnings except the missing-document one, which the Documents section shows next to the upload. */
  protected readonly warnings = computed(() =>
    (this.preview()?.warnings ?? []).filter((warning) => !warning.startsWith(DOCUMENT_MISSING_MESSAGE)),
  );

  protected readonly documentRequired = computed(() => this.preview()?.documentRequired ?? false);

  /** V3 §8: a mandatory document is missing (uploaded and queued files both count). */
  protected readonly documentMissing = computed(
    () => this.documentRequired() && this.documents().length + this.queued().length === 0,
  );

  protected readonly documentMissingMessage = DOCUMENT_MISSING_MESSAGE;

  /** The Documents section shows while documents can be added, and on saved requests to list them. */
  protected readonly showDocuments = computed(() => !!this.context() && (!!this.request() || this.editable()));

  /** The balance box: totals over every deduction priority of the selected Leave Type. */
  protected readonly balanceSummary = computed(() => {
    const rows = this.balances();
    const sum = (pick: (b: RuleBalance) => number) => rows.reduce((total, b) => total + pick(b), 0);
    return {
      opening: sum((b) => b.opening),
      adjusted: sum((b) => b.adjusted),
      carriedForward: sum((b) => b.carriedForward),
      accrued: sum((b) => b.accrued),
      taken: sum((b) => b.taken),
      forfeitedOrEncashed: sum((b) => b.forfeited + b.encashed),
      pending: sum((b) => b.pending),
      available: sum((b) => b.available),
    };
  });

  /** The balance grid rows in deduction order (V3 §9). */
  protected readonly balanceRows = computed(() => [...this.balances()].sort((a, b) => a.deductionPriority - b.deductionPriority));

  /** V3 §9: Available shows 0 instead of a negative figure when the Leave Type does not allow negative leave. */
  protected shown(available: number, type: CaptureLeaveType): number {
    return available < 0 && !type.allowNegativeBalance ? 0 : available;
  }

  /** No. of Days: the latest calculation, or the saved total. */
  protected readonly requestTotal = computed(() => this.preview()?.totalUnits ?? this.request()?.totalUnits ?? null);

  protected readonly singleDay = signal(false);

  constructor() {
    // Files queued on a new request that failed to upload, or a submit that failed, after its draft was saved (see save()).
    const state = this.router.currentNavigation()?.extras.state as { uploadFailures?: string[]; submitError?: string } | undefined;
    const failures = state?.uploadFailures;
    if (failures?.length) {
      this.showDocumentError(
        'Upload failed',
        `The draft was saved, but ${failures.join(', ')} could not be uploaded. Please upload ${failures.length === 1 ? 'it' : 'them'} again.`,
      );
    }

    this.employeeSearches
      .pipe(
        debounceTime(250),
        distinctUntilChanged(),
        switchMap((text) => (text.trim().length < 2 ? of([]) : this.requests.searchEmployees(text.trim()))),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({ next: (options) => this.employeeOptions.set(options), error: () => this.employeeOptions.set([]) });

    this.form.valueChanges
      .pipe(
        debounceTime(400),
        switchMap(() => {
          const values = this.values();
          const employeeId = this.employeeId();

          this.singleDay.set(!!values.startDate && values.startDate === values.endDate);
          if (!this.editable() || !values.leaveTypeId || !values.startDate || !values.endDate || (this.mode === 'hr' && !employeeId)) {
            this.preview.set(null);
            return of(null);
          }
          this.previewing.set(true);
          return this.requests.preview(this.mode, employeeId, values, this.request()?.id ?? null);
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe({
        next: (preview) => {
          this.previewing.set(false);
          if (preview) {
            this.preview.set(preview);
            this.showServerErrors(preview.errors);
          }
        },
        error: () => this.previewing.set(false),
      });

    this.form.controls.leaveTypeId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((typeId) => {
      this.selectedTypeId.set(typeId);
      // Reasons belong to one Leave Type.
      const reasonId = this.form.controls.leaveReasonId.value;
      const type = this.context()?.leaveTypes.find((t) => t.id === typeId);
      if (reasonId !== null && !type?.reasons.some((r) => r.id === reasonId)) {
        this.form.controls.leaveReasonId.setValue(null, { emitEvent: false });
      }
      // V3: on Request Leave (Self-Service) the document description follows the Leave Type until the user types.
      if (this.mode === 'self') {
        const previous = this.autoDescription;
        this.autoDescription = type ? `${type.description} supporting document` : '';
        if (!this.documentDescription() || this.documentDescription() === previous) {
          this.documentDescription.set(this.autoDescription);
        }
      }
    });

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
      this.request.set(null);
      // Dates chosen on My Calendar arrive as ?from=yyyy-MM-dd&to=yyyy-MM-dd.
      const query = this.route.snapshot.queryParamMap;
      const isoDate = /^\d{4}-\d{2}-\d{2}$/;
      const from = query.get('from');
      const to = query.get('to') ?? from;
      if (from && to && isoDate.test(from) && isoDate.test(to)) {
        this.form.patchValue({ startDate: fromIsoDate(from), endDate: fromIsoDate(to) }, { emitEvent: false });
        this.singleDay.set(from === to);
      }
      if (this.mode === 'self') {
        this.loadContext(null);
      } else {
        this.loading.set(false);
      }
      return;
    }

    this.requests.get(this.mode, this.id).subscribe({
      next: (request) => {
        this.request.set(request);
        this.employeeId.set(request.employeeId);
        this.resetForm(request);
        this.loadContext(request.employeeId);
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
    void this.router.navigate([this.listLink]);
  }

  /** "3508 | EMP0001 - Jayden Botha". */
  protected employeeLabel(employee: { id: number; empCode: string | null; fullName: string }): string {
    return `${employee.id} | ${employee.empCode ?? '—'} - ${employee.fullName}`;
  }

  protected amount(value: number): string {
    return value.toFixed(2);
  }

  protected signed(value: number): string {
    return `${value > 0 ? '+' : ''}${value.toFixed(2)}`;
  }

  protected errorFor(field: Field): string | null {
    return controlError(this.form.controls[field], LABELS[field]);
  }

  protected dayName(iso: string): string {
    return DAY_NAMES[fromIsoDate(iso).getDay()];
  }

  protected entitlementHint(type: CaptureLeaveType): string {
    const basis = type.leaveBaseType === 'WorkingDays' ? 'Working days' : 'Calendar days';
    const holidays =
      type.leaveBaseType === 'CalendarDays' ? (type.includePublicHolidays ? ', public holidays counted' : ', public holidays not counted') : '';
    return `${basis} in ${type.balanceUnit.toLowerCase()}${holidays}.`;
  }

  /**
   * Saves the request. With `submit` (new requests only), the new draft is submitted for approval
   * straight away; if that fails, or approval processing is off, it stays a draft and opens with the reason.
   */
  protected save(submit = false): void {
    this.bannerError.set(null);
    if (this.form.invalid || (this.mode === 'hr' && !this.employeeId())) {
      this.form.markAllAsTouched();
      this.showError('Not saved', 'Correct the highlighted fields, then save again.');
      return;
    }

    const values = this.values();
    const saved = this.request();
    const call = saved
      ? this.requests.update(this.mode, saved.id, saved.version, values)
      : this.requests.create(this.mode, this.employeeId(), values);

    this.saving.set(true);
    call.subscribe({
      next: (result) => {
        if (!saved) {
          // The draft now has a document number: upload the queued files, submit it if asked, then open it.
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
              this.snackBar.open(
                submitted?.status === 'Approved'
                  ? `LR-${result.id} was approved automatically${withDocuments}.`
                  : submitted
                    ? `LR-${result.id} submitted for approval${withDocuments}.`
                    : `Leave request saved as draft (LR-${result.id})${withDocuments}.`,
                'Close',
                { duration: 4000 },
              );
              const state = { uploadFailures: failed.length ? failed : undefined, submitError: submitError ?? undefined };
              void this.router.navigate([this.listLink, result.id], {
                replaceUrl: true,
                state: state.uploadFailures || state.submitError ? state : undefined,
              });
            });
          return;
        }
        this.saving.set(false);
        this.snackBar.open(result.status === 'Submitted' ? 'Changes saved and resubmitted for approval.' : 'Leave request updated.', 'Close', { duration: 4000 });
        this.request.set(result);
        this.resetForm(result);
        if (this.history().open) {
          this.fetchHistory();
        }
      },
      error: (error: HttpErrorResponse) => this.saveFailed(error),
    });
  }

  /** Submits the saved draft for approval: it is checked again and its days are held as pending. */
  protected submitRequest(): void {
    const saved = this.request();
    if (!saved) {
      return;
    }
    if (this.form.dirty) {
      this.showError('Not submitted', 'Save your changes first, then submit the request.');
      return;
    }
    confirmAction(this.dialog, {
      title: `Submit LR-${saved.id} for approval`,
      message:
        `${this.units(saved.totalUnits, saved.balanceUnit)} will be held as pending until the request is approved or declined. ` +
        'It can still be changed until the first approver acts on it.',
      confirmLabel: 'Submit',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.saving.set(true);
      this.bannerError.set(null);
      this.requests.submit(this.mode, saved.id, saved.version).subscribe({
        next: (result) => {
          this.saving.set(false);
          this.request.set(result);
          this.resetForm(result);
          this.snackBar.open(
            result.status === 'Approved' ? `LR-${result.id} was approved automatically.` : `LR-${result.id} submitted for approval.`,
            'Close',
            { duration: 4000 },
          );
          if (this.history().open) {
            this.fetchHistory();
          }
        },
        error: (error: HttpErrorResponse) => this.saveFailed(error, 'Not submitted'),
      });
    });
  }

  protected cancelRequest(): void {
    const saved = this.request();
    if (!saved) {
      return;
    }
    const approved = saved.status === 'Approved';
    const data: CancelAssignmentDialogData = {
      label: `${approved ? 'approved ' : ''}leave request LR-${saved.id} (${this.date(saved.startDate)} – ${this.date(saved.endDate)})`,
      noun: 'leave request',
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
        this.requests.cancel(this.mode, saved.id, saved.version, reason).subscribe({
          next: (result) => {
            this.saving.set(false);
            this.request.set(result);
            this.resetForm(result);
            this.preview.set(null);
            this.snackBar.open('Leave request cancelled.', 'Close', { duration: 4000 });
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

  protected canChangeDocuments(): boolean {
    const status = this.request()?.status;
    return status === 'Draft' || status === 'Submitted';
  }

  protected documentUrl(document: LeaveDocument): string {
    return this.requests.documentUrl(this.mode, this.request()!.id, document.id);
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
    const saved = this.request();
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
    this.requests.upload(this.mode, saved.id, file, this.documentDescription(), this.replacing()?.id ?? null).subscribe({
      next: () => {
        this.uploading.set(false);
        input.value = '';
        this.documentDescription.set(this.autoDescription);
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
    const saved = this.request();
    if (!saved) {
      return;
    }
    this.requests.deleteDocument(this.mode, saved.id, document.id).subscribe({
      next: () => this.loadDocuments(),
      error: (error: HttpErrorResponse) => this.showDocumentError('Not deleted', error.error?.title ?? 'The document could not be deleted.'),
    });
  }

  protected removeQueued(index: number): void {
    this.queued.update((items) => items.filter((_, i) => i !== index));
  }

  /** Checks a file against the upload rules and adds it to the queue of a new request. */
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
    this.documentDescription.set(this.autoDescription);
  }

  /** Submits a just-saved draft; a failure (or processing switched off) leaves it a draft with the reason. */
  private submitNew(draft: LeaveRequest): Observable<{ submitted: LeaveRequest | null; submitError: string | null }> {
    if (!draft.actions?.canSubmit) {
      return of({
        submitted: null,
        submitError: draft.actions?.processingEnabled === false
          ? 'Approval processing is switched off, so the request was saved as a draft.'
          : 'The request was saved as a draft, but you cannot submit it.',
      });
    }
    return this.requests.submit(this.mode, draft.id, draft.version).pipe(
      map((submitted) => ({ submitted, submitError: null })),
      catchError((error: HttpErrorResponse) =>
        of({ submitted: null, submitError: `The request was saved as a draft, but it could not be submitted: ${failureText(error)}` }),
      ),
    );
  }

  /** Uploads the queued files one by one; emits the names of the files that failed. */
  private uploadQueued(requestId: number): Observable<string[]> {
    const items = this.queued();
    if (!items.length) {
      return of([]);
    }
    return from(items).pipe(
      concatMap((item) =>
        this.requests.upload(this.mode, requestId, item.file, item.description, null).pipe(
          map(() => null),
          catchError(() => of(item.file.name)),
        ),
      ),
      toArray(),
      map((results) => results.filter((name): name is string => name !== null)),
    );
  }

  protected fileSize(bytes: number): string {
    return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  // ---------- Internals ----------

  private loadContext(employeeId: number | null): void {
    this.requests.context(this.mode, employeeId).subscribe({
      next: (context) => {
        this.context.set(context);
        this.employeeId.set(context.employee.id);
        this.selectedTypeId.set(this.form.controls.leaveTypeId.value);
        this.loading.set(false);
        // Calculate a saved draft straight away so its days and balances show.
        this.form.updateValueAndValidity();
      },
      error: (error: HttpErrorResponse) => this.failLoad(error),
    });
  }

  private loadDocuments(): void {
    const saved = this.request();
    if (!saved) {
      return;
    }
    this.requests.documents(this.mode, saved.id).subscribe({
      next: (documents) => this.documents.set(documents),
      error: () => this.documents.set([]),
    });
  }

  private fetchHistory(): void {
    const saved = this.request();
    if (!saved) {
      return;
    }
    this.requests.history(this.mode, saved.id).subscribe({
      next: (entries) => this.history.set({ open: true, loading: false, entries }),
      error: () => this.history.set({ open: true, loading: false, entries: [] }),
    });
  }

  private values(): LeaveRequestValues {
    const raw = this.form.getRawValue();
    return {
      leaveTypeId: raw.leaveTypeId,
      startDate: raw.startDate ? toIsoDate(raw.startDate) : null,
      endDate: raw.endDate ? toIsoDate(raw.endDate) : null,
      firstDayIsHalfDay: raw.firstDayIsHalfDay,
      lastDayIsHalfDay: raw.lastDayIsHalfDay,
      leaveReasonId: raw.leaveReasonId,
      manualDocumentNumber: raw.manualDocumentNumber.trim(),
      notes: raw.notes.trim(),
    };
  }

  private resetForm(request: LeaveRequest | null): void {
    this.form.reset(
      {
        leaveTypeId: request?.leaveTypeId ?? null,
        startDate: request ? fromIsoDate(request.startDate) : null,
        endDate: request ? fromIsoDate(request.endDate) : null,
        firstDayIsHalfDay: request?.firstDayIsHalfDay ?? false,
        lastDayIsHalfDay: request?.lastDayIsHalfDay ?? false,
        leaveReasonId: request?.leaveReasonId ?? null,
        manualDocumentNumber: request?.manualDocumentNumber ?? '',
        notes: request?.notes ?? '',
      },
      { emitEvent: false },
    );
    this.selectedTypeId.set(request?.leaveTypeId ?? null);
    if (this.editable()) {
      this.form.enable({ emitEvent: false });
    } else {
      this.form.disable({ emitEvent: false });
    }
  }

  /** Puts the preview's field errors on their controls; record-level errors are shown in the calculation panel. */
  private showServerErrors(errors: Record<string, string[]>): void {
    for (const field of Object.keys(LABELS) as Field[]) {
      const control = this.form.controls[field];
      const messages = errors[field];
      if (messages?.length) {
        control.setErrors({ ...(control.errors ?? {}), server: messages[0] });
        control.markAsTouched();
      } else if (control.errors?.['server']) {
        const { server: _server, ...rest } = control.errors;
        control.setErrors(Object.keys(rest).length ? rest : null);
      }
    }
  }

  private saveFailed(error: HttpErrorResponse, title = 'Not saved'): void {
    this.saving.set(false);
    const unplaced = applyServerErrors(this.form, error);
    if (error.status === 400 && error.error?.errors) {
      this.showError(title, unplaced.length ? unplaced.join(' ') : 'Correct the highlighted fields, then save again.');
      return;
    }
    this.conflict.set(error.status === 409 || error.status === 404);
    this.showError(title, saveFailureMessage(error, 'leave request'));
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
      error.status === 403
        ? (error.error?.title ?? 'Your user is not linked to an employee record.')
        : error.status === 404
          ? 'The leave request does not exist, or it belongs to another employee.'
          : 'Check that the Platinum Leave API is running, then try again.',
    );
    this.loading.set(false);
  }
}
