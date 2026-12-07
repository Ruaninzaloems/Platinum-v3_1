import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';

import { failureText } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import {
  ConversionPreview,
  ConversionResult,
  PlannedLeaveType,
  PlannedScheme,
  PlannedSchemeLink,
} from './legacy-conversion.models';
import { LegacyConversionService } from './legacy-conversion.service';

type Step = 'types' | 'schemes' | 'review' | 'done';

const STEPS: { key: Exclude<Step, 'done'>; label: string }[] = [
  { key: 'types', label: 'Leave Types' },
  { key: 'schemes', label: 'Leave Schemes' },
  { key: 'review', label: 'Review & Convert' },
];

/**
 * Configuration › Leave › Legacy Conversion: a one-off wizard that converts the legacy EMS Leave Types (Absence Types)
 * and Leave Schemes into Platinum Leave. Available only once Leave Setup is configured and before any V2 Leave Type
 * or Leave Scheme exists.
 */
@Component({
  selector: 'app-legacy-conversion',
  imports: [DatePipe, ErrorPopup, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './legacy-conversion.html',
  styleUrl: './legacy-conversion.scss',
})
export class LegacyConversionPage {
  private readonly conversion = inject(LegacyConversionService);
  private readonly dialog = inject(MatDialog);

  protected readonly steps = STEPS;
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  /** Why the conversion is not available (Leave Setup incomplete, already converted, no legacy data). */
  protected readonly unavailable = signal<string | null>(null);
  protected readonly preview = signal<ConversionPreview | null>(null);
  protected readonly step = signal<Step>('types');
  protected readonly selectedTypes = signal<ReadonlySet<number>>(new Set());
  protected readonly selectedSchemes = signal<ReadonlySet<number>>(new Set());
  protected readonly expanded = signal<ReadonlySet<number>>(new Set());
  protected readonly converting = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly result = signal<ConversionResult | null>(null);

  protected readonly convertibleTypes = computed(() => this.preview()?.leaveTypes.filter((t) => t.canConvert) ?? []);
  protected readonly blockedTypes = computed(() => this.preview()?.leaveTypes.filter((t) => !t.canConvert) ?? []);
  protected readonly convertibleSchemes = computed(() => this.preview()?.schemes.filter((s) => s.canConvert) ?? []);
  protected readonly blockedSchemes = computed(() => this.preview()?.schemes.filter((s) => !s.canConvert) ?? []);

  protected readonly chosenTypes = computed(() => this.convertibleTypes().filter((t) => this.selectedTypes().has(t.absenceTypeId)));
  protected readonly chosenSchemes = computed(() =>
    this.convertibleSchemes().filter((s) => this.selectedSchemes().has(s.legacySchemeId)),
  );

  protected readonly summary = computed(() => {
    const types = this.chosenTypes();
    const schemes = this.chosenSchemes();
    const links = schemes.flatMap((scheme) => scheme.links);
    const kept = links.filter((link) => this.linkKept(link)).length;
    return {
      types: types.length,
      rules: types.reduce((total, type) => total + type.rules.length, 0),
      paymentChecks: types.reduce((total, type) => total + type.rules.filter((rule) => rule.paymentNeedsCheck).length, 0),
      warnings: types.reduce((total, type) => total + this.warningCount(type), 0),
      schemes: schemes.length,
      links: kept,
      droppedLinks: links.length - kept,
      notConvertedTypes: (this.preview()?.leaveTypes.length ?? 0) - types.length,
      notConvertedSchemes: (this.preview()?.schemes.length ?? 0) - schemes.length,
    };
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.unavailable.set(null);
    this.conversion.status().subscribe({
      next: (status) => {
        if (!status.available) {
          this.unavailable.set(status.reason ?? 'The legacy conversion is not available.');
          this.loading.set(false);
          return;
        }

        this.conversion.preview().subscribe({
          next: (preview) => this.start(preview),
          error: (error: HttpErrorResponse) => this.failLoad(error),
        });
      },
      error: (error: HttpErrorResponse) => this.failLoad(error),
    });
  }

  // ----- Selection -----------------------------------------------------------------------------------------------

  protected toggleType(type: PlannedLeaveType): void {
    this.selectedTypes.update((set) => toggled(set, type.absenceTypeId));
  }

  protected toggleScheme(scheme: PlannedScheme): void {
    this.selectedSchemes.update((set) => toggled(set, scheme.legacySchemeId));
  }

  protected selectAllTypes(selected: boolean): void {
    this.selectedTypes.set(new Set(selected ? this.convertibleTypes().map((t) => t.absenceTypeId) : []));
  }

  protected selectAllSchemes(selected: boolean): void {
    this.selectedSchemes.set(new Set(selected ? this.convertibleSchemes().map((s) => s.legacySchemeId) : []));
  }

  protected toggleExpanded(type: PlannedLeaveType): void {
    this.expanded.update((set) => toggled(set, type.absenceTypeId));
  }

  /** A scheme link is converted only when its Leave Type can be converted and is selected. */
  protected linkKept(link: PlannedSchemeLink): boolean {
    return link.leaveTypeCanConvert && this.selectedTypes().has(link.absenceTypeId);
  }

  protected droppedReason(link: PlannedSchemeLink): string {
    return link.leaveTypeCanConvert
      ? 'Not converted: this Leave Type is not selected in step 1.'
      : 'Not converted: this Leave Type cannot be converted.';
  }

  protected keptLinks(scheme: PlannedScheme): PlannedSchemeLink[] {
    return scheme.links.filter((link) => this.linkKept(link));
  }

  protected droppedLinks(scheme: PlannedScheme): PlannedSchemeLink[] {
    return scheme.links.filter((link) => !this.linkKept(link));
  }

  protected warningCount(type: PlannedLeaveType): number {
    return type.warnings.length + type.rules.reduce((total, rule) => total + rule.warnings.length, 0);
  }

  protected paymentChecks(type: PlannedLeaveType): number {
    return type.rules.filter((rule) => rule.paymentNeedsCheck).length;
  }

  // ----- Navigation ----------------------------------------------------------------------------------------------

  protected stepIndex(step: Step): number {
    return step === 'done' ? STEPS.length : STEPS.findIndex((s) => s.key === step);
  }

  protected go(step: Step): void {
    this.error.set(null);
    this.step.set(step);
    window.scrollTo?.({ top: 0 });
  }

  protected convert(): void {
    const summary = this.summary();
    confirmAction(this.dialog, {
      title: 'Convert the legacy leave configuration?',
      message:
        `${plural(summary.types, 'Leave Type')} with ${plural(summary.rules, 'deduction priority', 'deduction priorities')} and ` +
        `${plural(summary.schemes, 'Leave Scheme')} will be created in Platinum Leave. The conversion can only run once: ` +
        'anything you leave out must be captured by hand afterwards.',
      confirmLabel: 'Convert',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }

      this.converting.set(true);
      this.error.set(null);
      this.conversion.convert([...this.selectedTypes()], [...this.selectedSchemes()]).subscribe({
        next: (result) => {
          this.result.set(result);
          this.converting.set(false);
          this.go('done');
        },
        error: (error: HttpErrorResponse) => {
          this.converting.set(false);
          this.error.set(`The conversion did not run: ${failureText(error)}`);
        },
      });
    });
  }

  protected plural = plural;

  private start(preview: ConversionPreview): void {
    this.preview.set(preview);
    this.selectAllTypes(true);
    this.selectAllSchemes(true);
    this.step.set('types');
    this.loading.set(false);
  }

  private failLoad(error: HttpErrorResponse): void {
    if (error.status === 409) {
      this.unavailable.set(failureText(error));
    } else {
      this.loadFailed.set(true);
    }

    this.loading.set(false);
  }
}

function toggled(set: ReadonlySet<number>, id: number): ReadonlySet<number> {
  const next = new Set(set);
  if (next.has(id)) {
    next.delete(id);
  } else {
    next.add(id);
  }

  return next;
}

function plural(count: number, noun: string, nouns = `${noun}s`): string {
  return `${count} ${count === 1 ? noun : nouns}`;
}
