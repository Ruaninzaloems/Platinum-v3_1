import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';

import { toIsoDate } from '../../../core/dates';
import {
  CaptureMode,
  LeaveRequestStatus,
  LeaveRequestSummary,
  SOURCE_LABELS,
  STATUS_CLASSES,
  STATUS_LABELS,
  formatIsoDate,
} from './leave-requests.models';
import { LeaveRequestsService } from './leave-requests.service';

/**
 * Leave Management › Capture Leave (HR): every captured request. Leave Management › Request Leave (Self-Service): the
 * signed-in employee's own requests. The route's `data.mode` picks which. Filters run on the loaded list.
 */
@Component({
  selector: 'app-leave-request-list',
  imports: [DatePipe, FormsModule, RouterLink, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './leave-request-list.html',
  styleUrl: './leave-list.scss',
})
export class LeaveRequestListPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly requests = inject(LeaveRequestsService);

  protected readonly mode = (this.route.snapshot.data['mode'] as CaptureMode) ?? 'hr';
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly statusClasses = STATUS_CLASSES;
  protected readonly sourceLabels = SOURCE_LABELS;
  protected readonly statuses = Object.keys(STATUS_LABELS) as LeaveRequestStatus[];
  protected readonly date = formatIsoDate;

  protected readonly items = signal<LeaveRequestSummary[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal<string | null>(null);
  protected readonly search = signal('');
  protected readonly status = signal<LeaveRequestStatus | ''>('');
  protected readonly from = signal<Date | null>(null);
  protected readonly to = signal<Date | null>(null);

  protected readonly filtering = computed(
    () => this.search().trim() !== '' || this.status() !== '' || this.from() !== null || this.to() !== null,
  );

  protected readonly filtered = computed(() => {
    const text = this.search().trim().toLowerCase();
    const status = this.status();
    const from = this.from() ? toIsoDate(this.from()!) : null;
    const to = this.to() ? toIsoDate(this.to()!) : null;
    return this.items().filter(
      (item) =>
        (!status || item.status === status) &&
        (!from || item.endDate >= from) &&
        (!to || item.startDate <= to) &&
        (!text ||
          String(item.id).includes(text) ||
          item.employeeName.toLowerCase().includes(text) ||
          (item.empCode ?? '').toLowerCase().includes(text) ||
          String(item.employeeId).includes(text) ||
          item.leaveType.toLowerCase().includes(text) ||
          (item.manualDocumentNumber ?? '').toLowerCase().includes(text)),
    );
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(null);
    this.requests.list(this.mode).subscribe({
      next: (items) => {
        this.items.set(items);
        this.loading.set(false);
      },
      error: (error) => {
        this.loadFailed.set(
          error?.status === 403
            ? (error.error?.title ?? 'Your user is not linked to an employee record.')
            : 'Check that the Platinum Leave API is running, then try again.',
        );
        this.loading.set(false);
      },
    });
  }

  protected clearFilters(): void {
    this.search.set('');
    this.status.set('');
    this.from.set(null);
    this.to.set(null);
  }

  protected days(units: number): string {
    return units.toFixed(2);
  }

  protected open(item: LeaveRequestSummary): void {
    void this.router.navigate([item.id], { relativeTo: this.route });
  }
}
