import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';

import { PositionApprovalOverview, PositionListItem } from './position-approvals.models';
import { PositionApprovalsService } from './position-approvals.service';

export type RoleFilter = 'all' | 'recommender' | 'approver' | 'any' | 'none';
export type HolderFilter = 'all' | 'vacant' | 'acting';

const PAGE_SIZE = 100;

/**
 * Configuration › Leave › Position Approvals: every enabled position with its holder, Leave roles
 * and reporting line, with search and filters.
 */
@Component({
  selector: 'app-position-approval-list',
  imports: [MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './position-approval-list.html',
  styleUrl: './position-approval-list.scss',
})
export class PositionApprovalListPage {
  private readonly service = inject(PositionApprovalsService);
  private readonly router = inject(Router);

  protected readonly overview = signal<PositionApprovalOverview | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly search = signal('');
  protected readonly departmentId = signal<number | null>(null);
  protected readonly divisionId = signal<number | null>(null);
  protected readonly role = signal<RoleFilter>('all');
  protected readonly holder = signal<HolderFilter>('all');
  protected readonly issuesOnly = signal(false);
  protected readonly shown = signal(PAGE_SIZE);

  protected readonly divisions = computed(() => {
    const department = this.departmentId();
    return (this.overview()?.divisions ?? []).filter((d) => department === null || d.departmentId === department);
  });

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const department = this.departmentId();
    const division = this.divisionId();
    const role = this.role();
    const holder = this.holder();
    const issuesOnly = this.issuesOnly();
    return (this.overview()?.positions ?? []).filter(
      (p) =>
        (!term ||
          p.description.toLowerCase().includes(term) ||
          (p.code?.toLowerCase().includes(term) ?? false) ||
          String(p.id) === term ||
          (p.holder.employeeName?.toLowerCase().includes(term) ?? false)) &&
        (department === null || p.departmentId === department) &&
        (division === null || p.divisionId === division) &&
        matchesRole(p, role) &&
        (holder === 'all' || (holder === 'vacant' ? p.holder.isVacant : p.holder.isActing)) &&
        (!issuesOnly || p.exceptionCount > 0),
    );
  });

  protected readonly visible = computed(() => this.filtered().slice(0, this.shown()));

  protected readonly filtering = computed(
    () =>
      !!this.search().trim() ||
      this.departmentId() !== null ||
      this.divisionId() !== null ||
      this.role() !== 'all' ||
      this.holder() !== 'all' ||
      this.issuesOnly(),
  );

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.overview().subscribe({
      next: (overview) => {
        this.overview.set(overview);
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
    this.shown.set(PAGE_SIZE);
  }

  protected onDepartment(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.departmentId.set(value ? Number(value) : null);
    this.divisionId.set(null);
    this.shown.set(PAGE_SIZE);
  }

  protected onDivision(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.divisionId.set(value ? Number(value) : null);
    this.shown.set(PAGE_SIZE);
  }

  protected onRole(event: Event): void {
    this.role.set((event.target as HTMLSelectElement).value as RoleFilter);
    this.shown.set(PAGE_SIZE);
  }

  protected onHolder(event: Event): void {
    this.holder.set((event.target as HTMLSelectElement).value as HolderFilter);
    this.shown.set(PAGE_SIZE);
  }

  protected onIssuesOnly(event: Event): void {
    this.issuesOnly.set((event.target as HTMLInputElement).checked);
    this.shown.set(PAGE_SIZE);
  }

  protected showMore(): void {
    this.shown.update((n) => n + PAGE_SIZE);
  }

  protected open(position: PositionListItem): void {
    void this.router.navigate(['/leave/configuration/approvals/positions', position.id]);
  }
}

function matchesRole(position: PositionListItem, role: RoleFilter): boolean {
  switch (role) {
    case 'recommender':
      return position.isLeaveRecommender;
    case 'approver':
      return position.isLeaveApprover;
    case 'any':
      return position.isLeaveRecommender || position.isLeaveApprover;
    case 'none':
      return !position.isLeaveRecommender && !position.isLeaveApprover;
    default:
      return true;
  }
}
