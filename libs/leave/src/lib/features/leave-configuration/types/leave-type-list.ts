import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';

import { LegacyConversionService } from '../legacy-conversion/legacy-conversion.service';
import { BALANCE_UNITS, LEAVE_BASE_TYPES, LeaveTypeListItem, labelOf } from './leave-types.models';
import { LeaveTypesService } from './leave-types.service';

/** Configuration › Leave › Leave Types: searchable list with Add / View / Edit. */
@Component({
  selector: 'app-leave-type-list',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './leave-type-list.html',
  styleUrl: './leave-type-list.scss',
})
export class LeaveTypeListPage {
  private readonly leaveTypes = inject(LeaveTypesService);
  private readonly router = inject(Router);

  /** The empty list offers the one-off legacy conversion while it is available (the Leave Configuration page checks). */
  protected readonly conversionAvailable = inject(LegacyConversionService).available;

  protected readonly types = signal<LeaveTypeListItem[]>([]);
  protected readonly search = signal('');
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);

  /** Client-side filter on description and classification. */
  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    return term
      ? this.types().filter(
          (type) =>
            type.description.toLowerCase().includes(term) ||
            (type.leaveClassification ?? '').toLowerCase().includes(term),
        )
      : this.types();
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.leaveTypes.list().subscribe({
      next: (types) => {
        this.types.set(types);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected baseType(type: LeaveTypeListItem): string {
    return labelOf(LEAVE_BASE_TYPES, type.leaveBaseType);
  }

  protected unit(type: LeaveTypeListItem): string {
    return labelOf(BALANCE_UNITS, type.balanceUnit);
  }

  protected open(type: LeaveTypeListItem, edit = false): void {
    void this.router.navigate(['/leave/configuration/leave/types', type.id], {
      queryParams: edit ? { edit: 1 } : {},
    });
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }
}
