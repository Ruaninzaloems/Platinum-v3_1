import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Router, RouterLink } from '@angular/router';
import { Subject, debounceTime, of, switchMap } from 'rxjs';

import { errorMessage } from '../position-approvals/position-approvals.models';
import {
  ApprovalHistoryEntry,
  ApprovalOverview,
  ApprovalPreview,
  EmployeeOption,
  METHOD_LABELS,
  TransactionType,
  WorkflowListItem,
} from './approval-workflows.models';
import { ApprovalWorkflowsService } from './approval-workflows.service';

type StatusFilter = 'all' | 'active' | 'inactive';

/**
 * Configuration › Leave › Approval Workflows: the Configured Approval Workflows, a preview of the workflow an
 * employee's transaction would use and the history of configuration changes. Each transaction type's approval method
 * is shown read-only; it is chosen on the Setup tab.
 */
@Component({
  selector: 'app-approval-workflow-list',
  imports: [DatePipe, MatIconModule, MatProgressSpinnerModule, RouterLink],
  templateUrl: './approval-workflow-list.html',
  styleUrl: './approval-workflows.scss',
})
export class ApprovalWorkflowListPage {
  private readonly service = inject(ApprovalWorkflowsService);
  private readonly router = inject(Router);

  protected readonly methodLabels = METHOD_LABELS;
  protected readonly overview = signal<ApprovalOverview | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);

  protected readonly search = signal('');
  protected readonly typeFilter = signal<TransactionType | ''>('');
  protected readonly statusFilter = signal<StatusFilter>('all');

  protected readonly previewType = signal<TransactionType>('CaptureLeave');
  protected readonly employeeSearch = signal('');
  protected readonly employeeOptions = signal<EmployeeOption[]>([]);
  protected readonly employee = signal<EmployeeOption | null>(null);
  protected readonly preview = signal<ApprovalPreview | null>(null);
  protected readonly previewError = signal<string | null>(null);

  protected readonly showHistory = signal(false);
  protected readonly history = signal<ApprovalHistoryEntry[] | null>(null);

  private readonly employeeSearches = new Subject<string>();

  protected readonly filtered = computed(() => {
    const term = this.search().trim().toLowerCase();
    const type = this.typeFilter();
    const status = this.statusFilter();
    return (this.overview()?.workflows ?? []).filter(
      (w) =>
        (!term || w.name.toLowerCase().includes(term) || w.scope.toLowerCase().includes(term)) &&
        (!type || w.transactionType === type) &&
        (status === 'all' || w.isActive === (status === 'active')),
    );
  });

  constructor() {
    this.employeeSearches
      .pipe(
        debounceTime(250),
        switchMap((term) => (term.trim().length < 2 ? of([]) : this.service.searchEmployees(term.trim()))),
        takeUntilDestroyed(),
      )
      .subscribe({ next: (options) => this.employeeOptions.set(options), error: () => this.employeeOptions.set([]) });
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.overview().subscribe({
      next: (overview) => {
        this.overview.set(overview);
        this.loading.set(false);
        if (this.showHistory()) {
          this.loadHistory();
        }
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

  protected onTypeFilter(event: Event): void {
    this.typeFilter.set((event.target as HTMLSelectElement).value as TransactionType | '');
  }

  protected onStatusFilter(event: Event): void {
    this.statusFilter.set((event.target as HTMLSelectElement).value as StatusFilter);
  }

  protected open(workflow: WorkflowListItem): void {
    void this.router.navigate(['/leave/configuration/approvals/workflows', workflow.id]);
  }

  protected onPreviewType(event: Event): void {
    this.previewType.set((event.target as HTMLSelectElement).value as TransactionType);
    this.runPreview();
  }

  protected onEmployeeSearch(event: Event): void {
    const term = (event.target as HTMLInputElement).value;
    this.employeeSearch.set(term);
    this.employeeSearches.next(term);
  }

  protected pickEmployee(option: EmployeeOption | null): void {
    this.employee.set(option);
    this.employeeSearch.set('');
    this.employeeOptions.set([]);
    this.preview.set(null);
    this.previewError.set(null);
    this.runPreview();
  }

  protected toggleHistory(): void {
    this.showHistory.update((shown) => !shown);
    if (this.showHistory()) {
      this.loadHistory();
    }
  }

  protected workflowName(id: number | null): string | null {
    return id === null ? null : (this.overview()?.workflows.find((w) => w.id === id)?.name ?? `Workflow ${id}`);
  }

  private runPreview(): void {
    const employee = this.employee();
    if (!employee) {
      return;
    }
    this.service.preview(this.previewType(), employee.id).subscribe({
      next: (preview) => {
        this.preview.set(preview);
        this.previewError.set(null);
      },
      error: (error: unknown) => {
        this.preview.set(null);
        this.previewError.set(errorMessage(error, 'The preview could not be loaded.'));
      },
    });
  }

  private loadHistory(): void {
    this.service.history(null, null).subscribe({
      next: (history) => this.history.set(history),
      error: () => this.history.set([]),
    });
  }
}
