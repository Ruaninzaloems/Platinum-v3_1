import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { RouterLink } from '@angular/router';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { Permission } from '../../../core/auth/permissions';
import { saveDownload, saveFailureMessage } from '../../../core/forms';
import { OperationProgressService } from '../../../core/operation-progress';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { OperationProgressPanel } from '../../../shared/operation-progress-panel';
import { toneClass } from '../../workspace/workspace.models';
import { LegacyOpeningBalances } from './legacy-opening-balances';
import { BulkUploadService, UPLOAD_TYPE_LABELS, UploadPreview, UploadResult, UploadRow, UploadType, UploadedBatch } from './bulk-upload.service';

/**
 * Leave Management › Bulk Upload: leave requests, opening balances, adjustments and encashments from Excel, one type
 * per file. Download the type's template, check the completed file (nothing is saved), then import it: the whole file
 * becomes ONE batch (BU-…), submitted for approval at once and approved or declined as a whole. It is all or nothing:
 * a single row with an error, or data that changed after the check, imports nothing.
 */
@Component({
  selector: 'app-bulk-upload',
  imports: [DatePipe, ErrorPopup, LegacyOpeningBalances, MatIconModule, OperationProgressPanel, RouterLink],
  templateUrl: './bulk-upload.html',
  styleUrl: '../employee-schemes/employee-scheme-import.scss',
  // The transaction type picker above the steps (Bulk Upload only).
  styles: '.type-picker { max-width: 320px; margin: 4px 0 12px; }',
})
export class BulkUploadPage {
  private readonly service = inject(BulkUploadService);
  private readonly dialog = inject(MatDialog);
  private readonly auth = inject(LeaveAuthService);
  private readonly operations = inject(OperationProgressService);

  /** The running import, while it runs: its progress is shown. */
  protected readonly operationId = signal<string | null>(null);

  protected readonly labels = UPLOAD_TYPE_LABELS;
  protected readonly types = signal<UploadType[] | null>(null);
  protected readonly type = signal<UploadType | null>(null);
  protected readonly file = signal<File | null>(null);
  protected readonly preview = signal<UploadPreview | null>(null);
  protected readonly result = signal<UploadResult | null>(null);
  protected readonly busy = signal<'template' | 'check' | 'problems' | 'import' | null>(null);
  /** The upload types could not be loaded: shown in place. */
  protected readonly typesError = signal<string | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Upload failed');
  protected readonly onlyProblems = signal(false);
  protected readonly comment = signal('');

  /** Upload a file, the list of uploaded batches, or the legacy opening balances. */
  protected readonly view = signal<'upload' | 'batches' | 'legacy'>('upload');

  /** Legacy opening balances need the opening-balance upload permissions (Leave Adjustments and Capture Opening Balances). */
  protected readonly mayConvertBalances = computed(() => {
    const granted = this.auth.permissions();
    return granted.has(Permission.LeaveAdjustments) && granted.has(Permission.OpeningBalances);
  });
  protected readonly batches = signal<UploadedBatch[] | null>(null);
  protected readonly batchesFailed = signal(false);
  protected readonly toneClass = toneClass;

  protected readonly rows = computed(() => {
    const rows = this.preview()?.rows ?? [];
    return this.onlyProblems() ? rows.filter((row) => row.status !== 'Ready' || row.warnings.length > 0) : rows;
  });

  /** The checked file has rows with errors or warnings: they can be downloaded. */
  protected readonly hasProblems = computed(() =>
    (this.preview()?.rows ?? []).some((row) => row.status !== 'Ready' || row.warnings.length > 0),
  );

  constructor() {
    this.service.types().subscribe({
      next: (types) => {
        this.types.set(types);
        this.type.set(types[0] ?? null);
      },
      error: (error: HttpErrorResponse) => {
        this.types.set([]);
        this.typesError.set(this.problemOf(error, 'The upload types could not be loaded. Reload the page to try again.'));
      },
    });
  }

  protected showView(view: 'upload' | 'batches' | 'legacy'): void {
    this.view.set(view);
    if (view === 'batches') {
      this.loadBatches();
    }
  }

  /** The upload tab's label of a batch's contents. */
  protected uploadTypeOf(item: UploadedBatch): UploadType {
    const types: Record<UploadedBatch['uploadType'], UploadType> = {
      LeaveRequests: 'LeaveRequest',
      OpeningBalances: 'OpeningBalance',
      Adjustments: 'Adjustment',
      Encashments: 'Encashment',
    };
    return types[item.uploadType];
  }

  protected loadBatches(): void {
    this.batchesFailed.set(false);
    this.batches.set(null);
    this.service.batches().subscribe({
      next: (batches) => this.batches.set(batches),
      error: () => this.batchesFailed.set(true),
    });
  }

  protected onType(event: Event): void {
    this.selectType((event.target as HTMLSelectElement).value as UploadType);
  }

  protected selectType(type: UploadType): void {
    if (type === this.type()) {
      return;
    }
    this.type.set(type);
    this.reset();
  }

  protected downloadTemplate(): void {
    const type = this.type();
    if (!type) {
      return;
    }
    this.busy.set('template');
    this.error.set(null);
    this.service.template(type).subscribe({
      next: (response) => {
        this.busy.set(null);
        saveDownload(response.body!, response.headers.get('Content-Disposition'), `leave-${type}-upload.xlsx`);
      },
      error: () => {
        this.busy.set(null);
        this.fail('Download failed', 'The template could not be downloaded. Please try again.');
      },
    });
  }

  protected chooseFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.[0] ?? null);
    this.preview.set(null);
    this.result.set(null);
    this.error.set(null);
  }

  protected check(): void {
    const type = this.type();
    const file = this.file();
    if (!type || !file) {
      return;
    }
    this.busy.set('check');
    this.error.set(null);
    this.result.set(null);
    this.service.preview(type, file).subscribe({
      next: (preview) => {
        this.busy.set(null);
        this.preview.set(preview);
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.preview.set(null);
        this.fail('Check failed', this.messageOf(error));
      },
    });
  }

  /** Downloads the checked file's rows with errors or warnings as Excel. */
  protected downloadProblems(): void {
    const type = this.type();
    const file = this.file();
    if (!type || !file) {
      return;
    }
    this.busy.set('problems');
    this.error.set(null);
    this.service.problems(type, file).subscribe({
      next: (response) => {
        this.busy.set(null);
        saveDownload(response.body!, response.headers.get('Content-Disposition'), `leave-${type}-upload-errors.xlsx`);
      },
      error: () => {
        this.busy.set(null);
        this.fail('Download failed', 'The error list could not be downloaded. Please try again.');
      },
    });
  }

  protected import(): void {
    const type = this.type();
    const file = this.file();
    const preview = this.preview();
    if (!type || !file || !preview || preview.ready === 0 || preview.errors > 0) {
      return;
    }
    confirmAction(this.dialog, {
      title: `Submit ${this.labels[type].toLowerCase()} for approval`,
      message:
        `Import ${this.plural(preview.ready, 'row')} as one bulk upload batch and submit it for approval now? ` +
        'The whole file is approved or declined together. Everything is checked again; if any row fails, nothing is imported.',
      confirmLabel: 'Submit for approval',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.busy.set('import');
      this.error.set(null);
      const operationId = this.operations.newId();
      this.operationId.set(operationId);
      this.service.import(type, file, preview.token, this.comment(), operationId).subscribe({
        next: (result) => {
          this.busy.set(null);
          this.operationId.set(null);
          this.result.set(result);
          this.preview.set(null);
          this.file.set(null);
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          this.operationId.set(null);
          if ((error.status === 409 || error.status === 400) && error.error?.preview) {
            this.preview.set(error.error.preview as UploadPreview); // the re-checked rows, each with its problems
          }
          this.fail('Not imported', this.messageOf(error));
        },
      });
    });
  }

  protected toggleProblems(event: Event): void {
    this.onlyProblems.set((event.target as HTMLInputElement).checked);
  }

  protected onComment(event: Event): void {
    this.comment.set((event.target as HTMLTextAreaElement).value);
  }

  protected statusClass(row: UploadRow): string {
    return row.status === 'Ready' ? (row.warnings.length ? 'status-draft' : 'status-active') : 'status-rejected';
  }

  protected plural(count: number, noun: string): string {
    return `${count} ${noun}${count === 1 ? '' : 's'}`;
  }

  private reset(): void {
    this.file.set(null);
    this.preview.set(null);
    this.result.set(null);
    this.error.set(null);
    this.comment.set('');
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  private messageOf(error: HttpErrorResponse): string {
    return typeof error.error?.title === 'string' ? error.error.title : saveFailureMessage(error, 'upload');
  }

  /** The API's own reason when it gave one (e.g. no permission), else `fallback`. */
  private problemOf(error: HttpErrorResponse, fallback: string): string {
    return typeof error.error?.title === 'string' ? error.error.title : fallback;
  }
}
