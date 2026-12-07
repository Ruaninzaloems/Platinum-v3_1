import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router } from '@angular/router';

import { ErrorPopup } from '../../../shared/error-popup';
import {
  EMPLOYMENT_LABELS,
  EmployeeLeaveCheck,
  EmployeeLeaveItem,
  EmployeeLeaveOverview,
  EmployeeLeaveState,
  EmploymentStatus,
  STATE_LABELS,
} from './employee-schemes.models';
import { EmployeeSchemesService } from './employee-schemes.service';

const PAGE_SIZE = 50;

type StateFilter = EmployeeLeaveState | 'all' | 'paused';

/**
 * Leave Management › Employee Leave Schemes (phase 1, read-only): every employee's V2 leave configuration state,
 * evaluated from current Payroll_Employee values. Shift and rotation are calendar context only.
 */
@Component({
  selector: 'app-employee-schemes',
  imports: [DatePipe, ErrorPopup, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './employee-schemes.html',
  styleUrl: './employee-schemes.scss',
})
export class EmployeeSchemesPage {
  private readonly service = inject(EmployeeSchemesService);
  private readonly router = inject(Router);

  protected readonly stateLabels = STATE_LABELS;
  protected readonly employmentLabels = EMPLOYMENT_LABELS;

  protected readonly overview = signal<EmployeeLeaveOverview | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly checking = signal(false);
  protected readonly lastCheck = signal<EmployeeLeaveCheck | null>(null);
  /** The check failed: shown in a pop-up. */
  protected readonly checkError = signal<string | null>(null);

  protected readonly search = signal('');
  protected readonly state = signal<StateFilter>('all');
  protected readonly employment = signal<EmploymentStatus | 'all'>('all');
  protected readonly conditionOfServiceId = signal<number | null>(null);
  protected readonly schemeId = signal<number | null>(null);
  protected readonly includeEndedBeforeV2 = signal(false);
  protected readonly page = signal(0);

  protected readonly conditions = computed(() =>
    [
      ...new Map(
        (this.overview()?.employees ?? [])
          .filter((e) => e.conditionOfServiceId !== null)
          .map((e) => [
            e.conditionOfServiceId!,
            e.conditionOfService ?? `#${e.conditionOfServiceId}`,
          ]),
      ).entries(),
    ].sort((a, b) => a[1].localeCompare(b[1])),
  );

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const state = this.state();
    const employment = this.employment();
    const cos = this.conditionOfServiceId();
    const scheme = this.schemeId();
    const includeEnded = this.includeEndedBeforeV2();
    return (this.overview()?.employees ?? []).filter(
      (e) =>
        (includeEnded || e.evaluationDate !== null || e.employmentStatus === 'DataError') &&
        (!term ||
          e.fullName.toLowerCase().includes(term) ||
          e.employeeNumber.includes(term) ||
          (e.empCode ?? '').toLowerCase().includes(term)) &&
        (state === 'all' || (state === 'paused' ? e.paused : e.state === state)) &&
        (employment === 'all' || e.employmentStatus === employment) &&
        (cos === null || e.conditionOfServiceId === cos) &&
        (scheme === null || e.currentAssignment?.leaveSchemeId === scheme),
    );
  });

  protected readonly pageCount = computed(() =>
    Math.max(1, Math.ceil(this.filtered().length / PAGE_SIZE)),
  );
  protected readonly pageRows = computed(() => {
    const page = Math.min(this.page(), this.pageCount() - 1);
    return this.filtered().slice(page * PAGE_SIZE, (page + 1) * PAGE_SIZE);
  });
  protected readonly currentPage = computed(() => Math.min(this.page(), this.pageCount() - 1));

  protected readonly endedBeforeV2 = computed(
    () =>
      (this.overview()?.employees ?? []).filter(
        (e) => e.evaluationDate === null && e.employmentStatus !== 'DataError',
      ).length,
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

  protected check(): void {
    this.checking.set(true);
    this.checkError.set(null);
    this.service.check().subscribe({
      next: (result) => {
        this.lastCheck.set(result);
        this.overview.set(result.overview);
        this.checking.set(false);
      },
      error: () => {
        this.checkError.set('The check could not be completed. Please try again.');
        this.checking.set(false);
      },
    });
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
    this.page.set(0);
  }

  protected onState(event: Event): void {
    this.state.set((event.target as HTMLSelectElement).value as StateFilter);
    this.page.set(0);
  }

  protected onEmployment(event: Event): void {
    this.employment.set((event.target as HTMLSelectElement).value as EmploymentStatus | 'all');
    this.page.set(0);
  }

  protected onCondition(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.conditionOfServiceId.set(value ? Number(value) : null);
    this.page.set(0);
  }

  protected onScheme(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.schemeId.set(value ? Number(value) : null);
    this.page.set(0);
  }

  protected onIncludeEnded(event: Event): void {
    this.includeEndedBeforeV2.set((event.target as HTMLInputElement).checked);
    this.page.set(0);
  }

  protected openImport(): void {
    void this.router.navigate(['/leave/leave-management/employee-schemes/import']);
  }

  /** Assigns employees the schemes converted from their legacy EMS schemes (or Not Entitled). */
  protected openLegacyConversion(): void {
    void this.router.navigate(['/leave/leave-management/employee-schemes/legacy']);
  }

  protected open(item: EmployeeLeaveItem): void {
    void this.router.navigate(['/leave/leave-management/employee-schemes', item.id]);
  }

  protected goTo(page: number): void {
    this.page.set(Math.max(0, Math.min(page, this.pageCount() - 1)));
  }

  protected stateClass(item: EmployeeLeaveItem): string {
    switch (item.state) {
      case 'Assigned':
        return 'status-active';
      case 'NotEntitled':
        return 'status-locked';
      case 'RequiresReview':
        return 'status-rejected';
      default:
        return 'status-draft';
    }
  }

  /** Review reasons for the employee and their additional Leave Types; details are on the employee page. */
  protected issueCount(item: EmployeeLeaveItem): number {
    return (
      item.reasons.length +
      item.extraLeaveTypes.reduce((sum, extra) => sum + extra.issues.length, 0)
    );
  }

  protected issueText(item: EmployeeLeaveItem): string {
    return [...item.reasons, ...item.extraLeaveTypes.flatMap((extra) => extra.issues)]
      .map((reason) => reason.message)
      .join('\n');
  }

  protected formatDate(iso: string | null): string {
    if (!iso) {
      return 'Open-ended';
    }
    const [year, month, day] = iso.split('-');
    return `${day}/${month}/${year}`;
  }
}
