import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';

import { saveDownload } from '../../../core/forms';
import { showMessage } from '../../../shared/error-popup';
import { ExportFormat } from '../types/leave-types.models';
import {
  ExportView,
  MAX_YEAR,
  MIN_YEAR,
  ObservedHoliday,
  PublicHolidayList,
  PublicHolidayListItem,
  dayMonth,
  formatIso,
  weekdayOf,
} from './public-holidays.models';
import { PublicHolidaysService } from './public-holidays.service';

/** A row of the year view: a configured holiday on its date, or a derived observed Monday. */
export type YearRow =
  | { kind: 'configured'; date: string; item: PublicHolidayListItem }
  | { kind: 'observed'; date: string; observed: ObservedHoliday };

/**
 * Configuration › Leave › Public Holidays. The year view lists the dates that are public holidays in the selected
 * year, including Mondays observed automatically for Sunday holidays; "All records" lists every configured record,
 * including disabled ones and ones whose year range needs correction.
 */
@Component({
  selector: 'app-public-holiday-list',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './public-holiday-list.html',
  styleUrl: './public-holiday-list.scss',
})
export class PublicHolidayListPage {
  private readonly holidays = inject(PublicHolidaysService);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);

  protected readonly minYear = MIN_YEAR;
  protected readonly maxYear = MAX_YEAR;
  protected readonly dayMonth = dayMonth;
  protected readonly weekdayOf = weekdayOf;
  protected readonly formatIso = formatIso;

  protected readonly year = signal(new Date().getFullYear());
  protected readonly view = signal<ExportView>('year');
  protected readonly data = signal<PublicHolidayList | null>(null);
  protected readonly search = signal('');
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly exporting = signal<ExportFormat | null>(null);

  private readonly term = computed(() => this.search().trim().toLowerCase());

  protected readonly yearRows = computed<YearRow[]>(() => {
    const data = this.data();
    if (!data) {
      return [];
    }
    const term = this.term();
    const configured: YearRow[] = data.records
      .filter((item) => item.appliesInYear && item.dateInYear)
      .filter((item) => !term || item.description.toLowerCase().includes(term))
      .map((item) => ({ kind: 'configured', date: item.dateInYear!, item }));
    const observed: YearRow[] = data.observed
      .filter((entry) => !term || entry.sourceDescription.toLowerCase().includes(term))
      .map((entry) => ({ kind: 'observed', date: entry.date, observed: entry }));
    return [...configured, ...observed].sort(
      (a, b) =>
        a.date.localeCompare(b.date) || (a.kind === b.kind ? 0 : a.kind === 'configured' ? -1 : 1),
    );
  });

  /** Distinct holiday dates in the year (a date with several reasons counts once). */
  protected readonly distinctDates = computed(
    () => new Set(this.yearRows().map((row) => row.date)).size,
  );

  protected readonly allRecords = computed(() => {
    const term = this.term();
    const records = this.data()?.records ?? [];
    return term
      ? records.filter(
          (item) =>
            item.description.toLowerCase().includes(term) ||
            item.applicability.toLowerCase().includes(term),
        )
      : records;
  });

  protected readonly needsCorrection = computed(
    () => this.data()?.records.filter((item) => item.rangeIssue).length ?? 0,
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.holidays.list(this.year()).subscribe({
      next: (data) => {
        this.data.set(data);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected changeYear(delta: number): void {
    this.setYear(this.year() + delta);
  }

  protected onYearInput(event: Event): void {
    const value = Number((event.target as HTMLInputElement).value);
    if (Number.isInteger(value) && value >= MIN_YEAR && value <= MAX_YEAR) {
      this.setYear(value);
    }
  }

  protected setView(view: ExportView): void {
    this.view.set(view);
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected open(id: number, edit = false): void {
    void this.router.navigate(['/leave/configuration/leave/holidays', id], {
      queryParams: edit ? { edit: 1 } : {},
    });
  }

  protected export(format: ExportFormat): void {
    this.exporting.set(format);
    this.holidays.export(this.year(), this.view(), format).subscribe({
      next: (response) => {
        this.exporting.set(null);
        saveDownload(
          response.body!,
          response.headers.get('Content-Disposition'),
          `public-holidays-${this.view() === 'all' ? 'all-records' : this.year()}.${format}`,
        );
      },
      error: () => {
        this.exporting.set(null);
        showMessage(this.dialog, 'Export failed', 'The export could not be created. Please try again.').subscribe();
      },
    });
  }

  private setYear(year: number): void {
    if (year < MIN_YEAR || year > MAX_YEAR || year === this.year()) {
      return;
    }
    this.year.set(year);
    this.load();
  }
}
