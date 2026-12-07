import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';

import { LeaveSchemeListItem, ValidityStatus } from './leave-schemes.models';
import { LeaveSchemesService } from './leave-schemes.service';

/** Configuration › Leave › Leave Schemes: searchable list with Add / View / Edit. */
@Component({
  selector: 'app-leave-scheme-list',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './leave-scheme-list.html',
  styleUrl: '../types/leave-type-list.scss',
})
export class LeaveSchemeListPage {
  private readonly schemes = inject(LeaveSchemesService);
  private readonly router = inject(Router);

  protected readonly items = signal<LeaveSchemeListItem[]>([]);
  protected readonly search = signal('');
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    return term
      ? this.items().filter(
          (item) =>
            item.description.toLowerCase().includes(term) ||
            (item.conditionOfService ?? '').toLowerCase().includes(term),
        )
      : this.items();
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.schemes.list().subscribe({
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

  protected statusClass(status: ValidityStatus): string {
    return status === 'Active'
      ? 'status-active'
      : status === 'Future'
        ? 'status-pending'
        : 'status-draft';
  }

  protected open(item: LeaveSchemeListItem, edit = false): void {
    void this.router.navigate(['/leave/configuration/leave/schemes', item.id], {
      queryParams: edit ? { edit: 1 } : {},
    });
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }
}
