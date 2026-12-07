import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';

import { LeaveRequestStatus, STATUS_CLASSES, STATUS_LABELS, formatIsoDate } from '../leave-requests/leave-requests.models';
import {
  ADJUSTMENT_TYPE_LABELS,
  LeaveAdjustmentSummary,
  LeaveAdjustmentType,
  adjustmentStatusLabel,
  signedUnits,
} from './leave-adjustments.models';
import { LeaveAdjustmentsService } from './leave-adjustments.service';

/** Leave Management › Leave Adjustments: every Opening Balance, Adjustment and Encashment. Filters run on the loaded list. */
@Component({
  selector: 'app-leave-adjustment-list',
  imports: [DatePipe, FormsModule, RouterLink, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './leave-adjustment-list.html',
  styleUrl: '../leave-requests/leave-list.scss',
})
export class LeaveAdjustmentListPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly adjustments = inject(LeaveAdjustmentsService);

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly statusClasses = STATUS_CLASSES;
  protected readonly typeLabels = ADJUSTMENT_TYPE_LABELS;
  protected readonly types = Object.keys(ADJUSTMENT_TYPE_LABELS) as LeaveAdjustmentType[];
  protected readonly statuses: LeaveRequestStatus[] = ['Draft', 'Submitted', 'Approved', 'Declined', 'Cancelled'];
  protected readonly date = formatIsoDate;
  protected readonly signed = signedUnits;
  protected readonly statusLabel = adjustmentStatusLabel;

  protected readonly items = signal<LeaveAdjustmentSummary[]>([]);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly search = signal('');
  protected readonly type = signal<LeaveAdjustmentType | ''>('');
  protected readonly status = signal<LeaveRequestStatus | ''>('');

  protected readonly filtering = computed(() => this.search().trim() !== '' || this.type() !== '' || this.status() !== '');

  protected readonly filtered = computed(() => {
    const text = this.search().trim().toLowerCase();
    const type = this.type();
    const status = this.status();
    return this.items().filter(
      (item) =>
        (!type || item.adjustmentType === type) &&
        (!status || item.status === status) &&
        (!text ||
          `la-${item.id}`.includes(text) ||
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
    this.loadFailed.set(false);
    this.adjustments.list().subscribe({
      next: (items) => {
        this.items.set(items);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected clearFilters(): void {
    this.search.set('');
    this.type.set('');
    this.status.set('');
  }

  protected open(item: LeaveAdjustmentSummary): void {
    void this.router.navigate([item.id], { relativeTo: this.route });
  }
}
