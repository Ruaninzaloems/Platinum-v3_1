import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { RouterLink } from '@angular/router';

import { saveDownload, saveFailureMessage } from '../../../core/forms';
import { confirmAction } from '../../../shared/confirm-dialog';
import { ErrorPopup } from '../../../shared/error-popup';
import { ImportPreview, ImportPreviewRow, formatIsoDate } from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

/**
 * Leave Management › Employee Leave Schemes › Import: download the Excel template, fill in Leave Scheme IDs, check the
 * file (nothing is saved) and import the valid rows. The import re-checks everything on the server and saves all
 * ready rows or none.
 */
@Component({
  selector: 'app-employee-scheme-import',
  imports: [ErrorPopup, MatIconModule, RouterLink],
  templateUrl: './employee-scheme-import.html',
  styleUrl: './employee-scheme-import.scss',
})
export class EmployeeSchemeImportPage {
  private readonly service = inject(EmployeeSchemesService);
  private readonly dialog = inject(MatDialog);

  protected readonly file = signal<File | null>(null);
  protected readonly preview = signal<ImportPreview | null>(null);
  protected readonly busy = signal<'template' | 'check' | 'import' | null>(null);
  /** An action failed: shown in a pop-up titled errorTitle. */
  protected readonly error = signal<string | null>(null);
  protected readonly errorTitle = signal('Not imported');
  protected readonly imported = signal<number | null>(null);
  protected readonly onlyProblems = signal(false);

  protected readonly rows = computed(() => {
    const rows = this.preview()?.rows ?? [];
    return this.onlyProblems() ? rows.filter((row) => row.status !== 'Ready') : rows;
  });

  protected downloadTemplate(): void {
    this.busy.set('template');
    this.error.set(null);
    this.service.importTemplate().subscribe({
      next: (response) => {
        this.busy.set(null);
        saveDownload(
          response.body!,
          response.headers.get('Content-Disposition'),
          'employee-leave-schemes-import.xlsx',
        );
      },
      error: (error: HttpErrorResponse) => {
        this.busy.set(null);
        this.fail('Download failed', saveFailureMessage(error, 'template'));
      },
    });
  }

  protected chooseFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.[0] ?? null);
    this.preview.set(null);
    this.imported.set(null);
    this.error.set(null);
  }

  protected check(): void {
    const file = this.file();
    if (!file) {
      return;
    }
    this.busy.set('check');
    this.error.set(null);
    this.imported.set(null);
    this.service.previewImport(file).subscribe({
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

  protected import(): void {
    const file = this.file();
    const preview = this.preview();
    if (!file || !preview || preview.ready === 0) {
      return;
    }
    const count = this.plural(preview.ready, 'scheme assignment');
    confirmAction(this.dialog, {
      title: 'Import leave schemes',
      message:
        `Create ${count}? ` +
        (preview.errors
          ? `${this.plural(preview.errors, 'row')} with errors will not be imported. `
          : '') +
        'Everything is checked again; if anything changed, nothing is imported.',
      confirmLabel: 'Import',
    }).subscribe((confirmed) => {
      if (!confirmed) {
        return;
      }
      this.busy.set('import');
      this.error.set(null);
      this.service.importFile(file, preview.token).subscribe({
        next: (result) => {
          this.busy.set(null);
          this.imported.set(result.imported);
          this.preview.set(null);
          this.file.set(null);
        },
        error: (error: HttpErrorResponse) => {
          this.busy.set(null);
          if (error.status === 409 && error.error?.preview) {
            this.preview.set(error.error.preview as ImportPreview); // the re-checked results
          }
          this.fail('Not imported', this.messageOf(error));
        },
      });
    });
  }

  protected toggleProblems(event: Event): void {
    this.onlyProblems.set((event.target as HTMLInputElement).checked);
  }

  protected statusClass(row: ImportPreviewRow): string {
    return row.status === 'Ready'
      ? 'status-active'
      : row.status === 'Skipped'
        ? 'status-draft'
        : 'status-rejected';
  }

  protected date(iso: string | null): string {
    return iso ? formatIsoDate(iso) : '—';
  }

  protected plural(count: number, noun: string): string {
    return `${count} ${noun}${count === 1 ? '' : 's'}`;
  }

  private fail(title: string, message: string): void {
    this.errorTitle.set(title);
    this.error.set(message);
  }

  private messageOf(error: HttpErrorResponse): string {
    return typeof error.error?.title === 'string'
      ? error.error.title
      : saveFailureMessage(error, 'import');
  }
}
