import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';

import { LeaveReasonListItem, StatusFilter } from './leave-reasons.models';
import { LeaveReasonsService } from './leave-reasons.service';

/** Configuration › Leave › Reasons for Leave: every reason with search, Leave Type and status filters. */
@Component({
  selector: 'app-leave-reason-list',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './leave-reason-list.html',
  styleUrl: './leave-reason-list.scss',
})
export class LeaveReasonListPage {
  private readonly reasons = inject(LeaveReasonsService);
  private readonly router = inject(Router);

  protected readonly items = signal<LeaveReasonListItem[]>([]);
  protected readonly search = signal('');
  protected readonly leaveTypeId = signal<number | null>(null);
  protected readonly status = signal<StatusFilter>('all');
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);

  /** Leave Types that have reasons, for the filter. */
  protected readonly leaveTypes = computed(() =>
    [...new Map(this.items().map((item) => [item.leaveTypeId, item.leaveType])).entries()].sort(
      (a, b) => a[1].localeCompare(b[1]),
    ),
  );

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const typeId = this.leaveTypeId();
    const status = this.status();
    return this.items().filter(
      (item) =>
        (!term ||
          item.description.toLowerCase().includes(term) ||
          item.leaveType.toLowerCase().includes(term)) &&
        (typeId === null || item.leaveTypeId === typeId) &&
        (status === 'all' || item.enabled === (status === 'enabled')),
    );
  });

  protected readonly filtering = computed(
    () => !!this.search().trim() || this.leaveTypeId() !== null || this.status() !== 'all',
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.reasons.list().subscribe({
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

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected onLeaveType(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.leaveTypeId.set(value ? Number(value) : null);
  }

  protected onStatus(event: Event): void {
    this.status.set((event.target as HTMLSelectElement).value as StatusFilter);
  }

  protected open(item: LeaveReasonListItem, edit = false): void {
    void this.router.navigate(['/leave/configuration/leave/reasons', item.id], {
      queryParams: edit ? { edit: 1 } : {},
    });
  }
}
