import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormArray,
  FormControl,
  FormGroup,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { forkJoin, map, startWith } from 'rxjs';

import { fromIsoDate, toIsoDate } from '../../../core/dates';
import { controlError, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { withImpactConfirmation } from '../../../shared/extras-impact';
import { HistoryPanel, HistoryRow } from '../types/history-panel';
import { LEAVE_BASE_TYPES, labelOf } from '../types/leave-types.models';
import { OPEN_END, rangesOverlap } from '../types/rule-dates';
import { EndSchemeDialog, EndSchemeDialogData } from './end-scheme-dialog';
import {
  ConditionOfService,
  LeaveScheme,
  LeaveSchemeValues,
  LeaveTypeOption,
  SchemeLink,
  ValidityStatus,
  defaultLinkEnd,
  defaultLinkStart,
} from './leave-schemes.models';
import { LeaveSchemesService } from './leave-schemes.service';

type Mode = 'create' | 'view' | 'edit';

type LinkGroup = FormGroup<{
  id: FormControl<number | null>;
  leaveTypeId: FormControl<number>;
  startDate: FormControl<Date | null>;
  endDate: FormControl<Date | null>;
  remove: FormControl<boolean>;
}>;

interface HistoryState {
  open: boolean;
  loading: boolean;
  failed: boolean;
  entries: HistoryRow[];
}

const CLOSED_HISTORY: HistoryState = { open: false, loading: false, failed: false, entries: [] };

/**
 * Configuration › Leave › Leave Schemes › Add / View / Edit: description, validity and the Leave Types the scheme
 * contains. The scheme inherits each Leave Type's rules unchanged; links can only be changed in Edit mode.
 */
@Component({
  selector: 'app-leave-scheme-editor',
  imports: [
    DatePipe,
    ErrorPopup,
    ReactiveFormsModule,
    RouterLink,
    MatDatepickerModule,
    MatIconModule,
    MatProgressSpinnerModule,
    HistoryPanel,
  ],
  templateUrl: './leave-scheme-editor.html',
  styleUrl: './leave-scheme-editor.scss',
})
export class LeaveSchemeEditorPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly schemes = inject(LeaveSchemesService);
  private readonly dialog = inject(MatDialog);
  private readonly snackBar = inject(MatSnackBar);
  private readonly fb = inject(NonNullableFormBuilder);

  private readonly id = Number(this.route.snapshot.paramMap.get('id')) || null;

  protected readonly mode = signal<Mode>(this.id ? 'view' : 'create');
  protected readonly scheme = signal<LeaveScheme | null>(null);
  protected readonly options = signal<LeaveTypeOption[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly bannerError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly history = signal<HistoryState>(CLOSED_HISTORY);
  protected readonly conditions = signal<ConditionOfService[]>([]);

  protected readonly links = this.fb.array<LinkGroup>([]);
  protected readonly form = this.fb.group({
    description: ['', [Validators.required, Validators.maxLength(200)]],
    conditionOfServiceId: this.fb.control<number | null>(null, Validators.required),
    startDate: this.fb.control<Date | null>(null, Validators.required),
    endDate: this.fb.control<Date | null>(null),
    links: this.links,
  });
  protected readonly selectedType = this.fb.control<number | null>(null);
  protected readonly rowErrors = signal<Record<number, string>>({});

  private readonly linkValues = toSignal(
    this.form.valueChanges.pipe(
      map(() => this.links.getRawValue()),
      startWith(this.links.getRawValue()),
    ),
    { initialValue: [] },
  );

  protected readonly editing = computed(() => this.mode() !== 'view');

  /** Payroll_ConditionOfService rows to offer: enabled ones plus the scheme's current (possibly disabled) one. */
  protected readonly conditionOptions = computed(() =>
    this.conditions().filter(
      (item) => item.enabled || item.id === this.scheme()?.conditionOfServiceId,
    ),
  );
  protected readonly today = computed(() => this.scheme()?.today ?? toIsoDate(new Date()));
  protected readonly optionById = computed(
    () => new Map(this.options().map((option) => [option.id, option])),
  );

  /** Leave Types that can still be added: valid on or after today and not already linked open-ended. */
  protected readonly selectableTypes = computed(() => {
    const today = this.today();
    const openLinked = new Set(
      this.linkValues()
        .filter((link) => !link.remove && !link.endDate)
        .map((link) => link.leaveTypeId),
    );
    return this.options().filter(
      (option) => (option.endDate ?? OPEN_END) >= today && !openLinked.has(option.id),
    );
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.bannerError.set(null);
    this.conflict.set(false);

    const lookups = {
      options: this.schemes.leaveTypeOptions(),
      conditions: this.schemes.conditionsOfService(),
    };
    if (!this.id) {
      forkJoin(lookups).subscribe({
        next: ({ options, conditions }) => {
          this.options.set(options);
          this.conditions.set(conditions);
          this.resetForm(null);
          this.loading.set(false);
        },
        error: () => this.failLoad(),
      });
      return;
    }

    forkJoin({ ...lookups, scheme: this.schemes.get(this.id) }).subscribe({
      next: ({ options, conditions, scheme }) => {
        this.options.set(options);
        this.conditions.set(conditions);
        this.scheme.set(scheme);
        const startInEdit =
          this.route.snapshot.queryParamMap.get('edit') === '1' &&
          this.mode() === 'view' &&
          scheme.status !== 'Ended';
        this.mode.set(startInEdit ? 'edit' : 'view');
        this.resetForm(scheme);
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
    this.resetForm(this.scheme());
  }

  protected cancel(): void {
    if (this.mode() === 'create') {
      void this.router.navigate(['/leave/configuration/leave/schemes']);
      return;
    }
    this.mode.set('view');
    this.bannerError.set(null);
    this.conflict.set(false);
    this.resetForm(this.scheme());
  }

  // ---- links ----

  protected addLink(): void {
    const option = this.options().find((item) => item.id === this.selectedType.value);
    const start = this.form.controls.startDate.value;
    if (!option) {
      return;
    }
    if (!start) {
      this.form.controls.startDate.markAsTouched();
      this.bannerError.set('Enter the scheme Start Date before adding leave types.');
      return;
    }

    const schemeEnd = this.form.controls.endDate.value
      ? toIsoDate(this.form.controls.endDate.value)
      : null;
    const linkStart = defaultLinkStart(this.today(), toIsoDate(start), option.startDate);
    const linkEnd = defaultLinkEnd(schemeEnd, option.endDate);
    this.links.push(this.linkGroup(null, option.id, linkStart, linkEnd));
    this.selectedType.setValue(null);
    this.bannerError.set(null);
  }

  /** New rows disappear; saved rows are marked and the server end-dates or deletes them on Submit. */
  protected removeLink(index: number): void {
    const group = this.links.at(index);
    if (group.controls.id.value === null) {
      this.links.removeAt(index);
      this.rowErrors.set({});
      return;
    }
    group.controls.remove.setValue(true);
    group.controls.startDate.disable();
    group.controls.endDate.disable();
  }

  protected undoRemove(index: number): void {
    const group = this.links.at(index);
    group.controls.remove.setValue(false);
    group.controls.startDate.enable();
    group.controls.endDate.enable();
  }

  protected savedLink(index: number): SchemeLink | undefined {
    const id = this.links.at(index).controls.id.value;
    return this.scheme()?.links.find((link) => link.id === id);
  }

  /** What Submit will do with a row marked for removal. */
  protected removalNote(index: number): string {
    const saved = this.savedLink(index);
    if (!saved) {
      return '';
    }
    return saved.hasTakenEffect
      ? `Will end on ${this.formatDate(saved.removalEndDate)}`
      : 'Will be deleted (it has not taken effect)';
  }

  protected option(leaveTypeId: number): LeaveTypeOption | undefined {
    return this.optionById().get(leaveTypeId);
  }

  protected baseType(leaveTypeId: number): string {
    return labelOf(LEAVE_BASE_TYPES, this.option(leaveTypeId)?.leaveBaseType);
  }

  protected linkError(index: number, field: 'startDate' | 'endDate'): string | null {
    return controlError(
      this.links.at(index).controls[field],
      field === 'startDate' ? 'Start Date' : 'End Date',
    );
  }

  protected errorFor(
    field: 'description' | 'conditionOfServiceId' | 'startDate' | 'endDate',
  ): string | null {
    const labels = {
      description: 'Description',
      conditionOfServiceId: 'Condition of Service',
      startDate: 'Start Date',
      endDate: 'End Date',
    };
    return controlError(this.form.controls[field], labels[field]);
  }

  protected statusClass(status: ValidityStatus | undefined): string {
    return status === 'Active'
      ? 'status-active'
      : status === 'Future'
        ? 'status-pending'
        : 'status-draft';
  }

  // ---- save / end ----

  protected submit(): void {
    this.bannerError.set(null);
    this.rowErrors.set({});
    this.applyCrossChecks();
    if (this.form.invalid || Object.keys(this.rowErrors()).length) {
      this.form.markAllAsTouched();
      this.bannerError.set('Correct the highlighted fields, then submit again.');
      return;
    }

    const values = this.toValues();
    const scheme = this.scheme();
    if (!scheme) {
      this.save(values);
      return;
    }

    const removals = values.links.filter((link) => link.remove).length;
    confirmAction(this.dialog, {
      title: 'Update leave scheme',
      message:
        `Save the changes to ${scheme.description}? They are recorded with effective date ${this.formatDate(scheme.today)}.` +
        (removals
          ? ` ${removals} leave type ${removals === 1 ? 'link is' : 'links are'} removed: links already in effect are end-dated, later ones are deleted.`
          : ''),
      confirmLabel: 'Save changes',
    }).subscribe((confirmed) => {
      if (confirmed) {
        this.save(values);
      }
    });
  }

  protected endScheme(): void {
    const scheme = this.scheme();
    if (!scheme) {
      return;
    }
    this.dialog
      .open<EndSchemeDialog, EndSchemeDialogData, string>(EndSchemeDialog, {
        data: { scheme },
        autoFocus: 'first-tabbable',
        panelClass: 'platinum-dialog',
      })
      .afterClosed()
      .subscribe((endDate) => {
        if (!endDate) {
          return;
        }
        this.saving.set(true);
        withImpactConfirmation(this.dialog, (confirmation) =>
          this.schemes.end(scheme.id, scheme.version, endDate, confirmation),
        ).subscribe({
          complete: () => this.saving.set(false),
          next: (ended) => {
            this.saving.set(false);
            this.showSaved(ended);
            this.snackBar.open('Leave Scheme Successfully Ended.', 'Close', { duration: 4000 });
          },
          error: (error: HttpErrorResponse) => {
            this.saving.set(false);
            this.showError(error);
          },
        });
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
    return userId ? ` by user ${userId}` : '';
  }

  protected formatDate(iso: string): string {
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }

  // ---- internals ----

  private save(values: LeaveSchemeValues): void {
    const scheme = this.scheme();
    // Link changes can supersede employees' additional Leave Types (or end what superseded them): preview and confirm.
    const request = scheme
      ? withImpactConfirmation(this.dialog, (confirmation) =>
          this.schemes.update(scheme.id, scheme.version, values, confirmation),
        )
      : this.schemes.create(values);

    this.saving.set(true);
    request.subscribe({
      complete: () => this.saving.set(false),
      next: (saved) => {
        this.saving.set(false);
        if (!scheme) {
          this.snackBar.open('Leave Scheme Submitted Successfully.', 'Close', { duration: 4000 });
          void this.router.navigate(['/leave/configuration/leave/schemes', saved.id], {
            replaceUrl: true,
          });
          return;
        }
        this.mode.set('view');
        this.showSaved(saved);
        this.snackBar.open('Leave Scheme Successfully Updated.', 'Close', { duration: 4000 });
      },
      error: (error: HttpErrorResponse) => {
        this.saving.set(false);
        this.showError(error);
      },
    });
  }

  private showSaved(scheme: LeaveScheme): void {
    this.scheme.set(scheme);
    this.bannerError.set(null);
    this.conflict.set(false);
    this.rowErrors.set({});
    if (this.mode() === 'view') {
      this.resetForm(scheme);
    }
    if (this.history().open) {
      this.fetchHistory();
    }
  }

  /** Field errors on their controls; "links[i].field" on that row; anything else in the banner. */
  private showError(error: HttpErrorResponse): void {
    const fieldErrors = (error.status === 400 ? error.error?.errors : null) as Record<
      string,
      string[]
    > | null;
    if (!fieldErrors) {
      this.conflict.set(error.status === 409 || error.status === 404);
      this.bannerError.set(saveFailureMessage(error, 'leave scheme'));
      return;
    }

    const banner: string[] = [];
    const rows: Record<number, string> = {};
    for (const [key, messages] of Object.entries(fieldErrors)) {
      const row = /^links\[(\d+)\](?:\.(\w+))?$/.exec(key);
      if (row) {
        const index = Number(row[1]);
        const control = row[2] ? this.links.at(index)?.get(row[2]) : null;
        if (control && control.enabled) {
          control.setErrors({ server: messages[0] });
          control.markAsTouched();
        } else {
          rows[index] = messages[0];
        }
        continue;
      }
      const control = key && key !== 'links' ? this.form.get(key) : null;
      if (control) {
        control.setErrors({ server: messages[0] });
        control.markAsTouched();
      } else {
        banner.push(...messages);
      }
    }
    this.rowErrors.set(rows);
    this.bannerError.set(
      banner.length ? banner.join(' ') : 'Correct the highlighted fields, then submit again.',
    );
  }

  /** Mirrors the server: ranges, both parent periods and no overlap for the same Leave Type. */
  private applyCrossChecks(): void {
    // Re-run the plain validators so messages from a previous attempt do not linger.
    for (const control of [
      this.form.controls.startDate,
      this.form.controls.endDate,
      ...this.links.controls.flatMap((group) => [group.controls.startDate, group.controls.endDate]),
    ]) {
      control.updateValueAndValidity({ emitEvent: false });
    }

    const value = this.form.getRawValue();
    if (!value.startDate) {
      return;
    }
    const schemeStart = toIsoDate(value.startDate);
    const schemeEnd = value.endDate ? toIsoDate(value.endDate) : OPEN_END;
    if (value.endDate && schemeEnd < schemeStart) {
      this.setMessage(
        this.form.controls.endDate,
        'End Date cannot be before the scheme Start Date.',
      );
      return;
    }

    const rows: Record<number, string> = {};
    const finalRanges: { index: number; typeId: number; start: string; end: string | null }[] = [];
    this.links.controls.forEach((group, index) => {
      const link = group.getRawValue();
      const saved = this.savedLink(index);
      if (link.remove) {
        if (saved?.hasTakenEffect) {
          finalRanges.push({
            index,
            typeId: link.leaveTypeId,
            start: saved.startDate,
            end: saved.removalEndDate,
          });
        }
        return;
      }
      if (!link.startDate) {
        this.setMessage(group.controls.startDate, 'Start Date is required.');
        return;
      }
      const start = toIsoDate(link.startDate);
      const end = link.endDate ? toIsoDate(link.endDate) : null;
      if (end && end < start) {
        this.setMessage(group.controls.endDate, 'End Date cannot be before Start Date.');
        return;
      }

      const option = this.option(link.leaveTypeId);
      const name = option?.description ?? 'This leave type';
      if (start < schemeStart || (end ?? OPEN_END) > schemeEnd) {
        rows[index] = `${name} must fall within the scheme dates.`;
      } else if (
        option &&
        (start < option.startDate || (end ?? OPEN_END) > (option.endDate ?? OPEN_END))
      ) {
        rows[index] =
          `${name} is only valid from ${this.formatDate(option.startDate)}${option.endDate ? ' to ' + this.formatDate(option.endDate) : ''}; the link must fall within that period.`;
      }
      finalRanges.push({ index, typeId: link.leaveTypeId, start, end });
    });

    for (const range of finalRanges) {
      const other = finalRanges.find(
        (candidate) =>
          candidate.index < range.index &&
          candidate.typeId === range.typeId &&
          rangesOverlap(candidate.start, candidate.end, range.start, range.end),
      );
      if (other && !rows[range.index]) {
        rows[range.index] =
          `${this.option(range.typeId)?.description ?? 'This leave type'} is already linked for overlapping dates; links for the same leave type cannot overlap.`;
      }
    }

    this.rowErrors.set(rows);
  }

  private setMessage(control: AbstractControl, message: string): void {
    control.setErrors({ message });
    control.markAsTouched();
  }

  private linkGroup(
    id: number | null,
    leaveTypeId: number,
    start: string,
    end: string | null,
  ): LinkGroup {
    return this.fb.group({
      id: this.fb.control<number | null>(id),
      leaveTypeId: this.fb.control(leaveTypeId),
      startDate: this.fb.control<Date | null>(fromIsoDate(start), Validators.required),
      endDate: this.fb.control<Date | null>(end ? fromIsoDate(end) : null),
      remove: this.fb.control(false),
    });
  }

  private resetForm(scheme: LeaveScheme | null): void {
    this.links.clear({ emitEvent: false });
    for (const link of scheme?.links ?? []) {
      this.links.push(this.linkGroup(link.id, link.leaveTypeId, link.startDate, link.endDate), {
        emitEvent: false,
      });
    }
    this.form.reset({
      description: scheme?.description ?? '',
      conditionOfServiceId: scheme?.conditionOfServiceId ?? null,
      startDate: scheme ? fromIsoDate(scheme.startDate) : null,
      endDate: scheme?.endDate ? fromIsoDate(scheme.endDate) : null,
    });
    this.rowErrors.set({});
    this.selectedType.setValue(null);
    if (this.mode() === 'view') {
      this.form.disable();
    } else {
      this.form.enable();
    }
  }

  private toValues(): LeaveSchemeValues {
    const value = this.form.getRawValue();
    return {
      description: value.description.trim(),
      conditionOfServiceId: value.conditionOfServiceId,
      startDate: value.startDate ? toIsoDate(value.startDate) : null,
      endDate: value.endDate ? toIsoDate(value.endDate) : null,
      links: this.links.getRawValue().map((link) => ({
        id: link.id,
        leaveTypeId: link.leaveTypeId,
        startDate: link.startDate ? toIsoDate(link.startDate) : null,
        endDate: link.endDate ? toIsoDate(link.endDate) : null,
        remove: link.remove,
      })),
    };
  }

  private fetchHistory(): void {
    const scheme = this.scheme();
    if (!scheme) {
      return;
    }
    this.history.update((state) => ({ ...state, loading: true, failed: false }));
    this.schemes.history(scheme.id).subscribe({
      next: (entries) =>
        this.history.set({
          open: true,
          loading: false,
          failed: false,
          entries: entries.map((entry) => ({ ...entry, subject: entry.leaveType })),
        }),
      error: () => this.history.set({ open: true, loading: false, failed: true, entries: [] }),
    });
  }

  private failLoad(): void {
    this.loadFailed.set(true);
    this.loading.set(false);
  }
}
