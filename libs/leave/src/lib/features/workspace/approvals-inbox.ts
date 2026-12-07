import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';

import { toIsoDate } from '../../core/dates';
import { STATUS_LABELS, formatIsoDate, formatUnits } from '../leave-management/leave-requests/leave-requests.models';
import {
  InboxExceptionItem,
  InboxView,
  RELATION_LABELS,
  TRANSACTION_TYPE_LABELS,
  TeamView,
  TransactionListItem,
  TransactionType,
  holdingText,
  periodText,
  toneClass,
} from './workspace.models';
import { WorkspaceService } from './workspace.service';

export type InboxTab = 'action' | 'override' | 'view' | 'team' | 'exceptions';

/**
 * Leave Management › My Approvals: one inbox for all five transaction types. "Awaiting my action" lists only what the
 * user's positions may approve now; the Master Approver's override list, HR and team "view only" lists and approval
 * exceptions are separate tabs, shown only to users who have them. Filters run on the loaded lists.
 */
@Component({
  selector: 'app-approvals-inbox',
  imports: [DatePipe, FormsModule, RouterLink, MatDatepickerModule, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './approvals-inbox.html',
})
export class ApprovalsInboxPage {
  private readonly workspace = inject(WorkspaceService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  protected readonly inbox = signal<InboxView | null>(null);
  protected readonly team = signal<TeamView | null>(null);
  protected readonly loadFailed = signal(false);
  protected readonly tab = signal<InboxTab>((this.route.snapshot.queryParamMap.get('tab') as InboxTab) ?? 'action');

  protected readonly search = signal('');
  protected readonly type = signal<TransactionType | ''>('');
  protected readonly department = signal('');
  protected readonly level = signal('');
  protected readonly from = signal<Date | null>(null);

  protected readonly typeLabels = TRANSACTION_TYPE_LABELS;
  protected readonly types = Object.keys(TRANSACTION_TYPE_LABELS) as TransactionType[];
  protected readonly relationLabels = RELATION_LABELS;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly toneClass = toneClass;
  protected readonly units = formatUnits;
  protected readonly holding = holdingText;

  protected readonly tabs = computed(() => {
    const inbox = this.inbox();
    const items = inbox?.items ?? [];
    const tabs: { id: InboxTab; label: string; count: number }[] = [
      { id: 'action', label: 'Awaiting my action', count: items.filter((i) => i.relation === 'Action').length },
    ];
    if (inbox?.capabilities.isMasterApprover) {
      tabs.push({ id: 'override', label: 'All outstanding (override)', count: items.filter((i) => i.relation === 'Override').length });
    }
    if (items.some((i) => i.relation === 'ViewOnly')) {
      tabs.push({ id: 'view', label: 'View only', count: items.filter((i) => i.relation === 'ViewOnly').length });
    }
    if (inbox?.capabilities.hasTeam) {
      tabs.push({ id: 'team', label: 'My team', count: this.team()?.requests.length ?? 0 });
    }
    if (inbox?.exceptions) {
      tabs.push({ id: 'exceptions', label: 'Exceptions', count: inbox.exceptions.length });
    }
    return tabs;
  });

  /** The rows of the selected tab, before filters. */
  private readonly tabRows = computed<TransactionListItem[]>(() => {
    const items = this.inbox()?.items ?? [];
    switch (this.tab()) {
      case 'override':
        return items.filter((i) => i.relation === 'Override');
      case 'view':
        return items.filter((i) => i.relation === 'ViewOnly');
      case 'team':
        return this.team()?.requests ?? [];
      case 'exceptions':
        return (this.inbox()?.exceptions ?? []).map((e) => e.transaction);
      default:
        return items.filter((i) => i.relation === 'Action');
    }
  });

  protected readonly departments = computed(() =>
    [...new Set(this.tabRows().map((r) => r.division ?? r.department).filter((d): d is string => !!d))].sort(),
  );

  protected readonly rows = computed(() => {
    const term = this.search().trim().toLowerCase();
    const type = this.type();
    const unit = this.department();
    const level = this.level();
    const picked = this.from();
    const from = picked ? toIsoDate(picked) : '';
    return this.tabRows().filter(
      (r) =>
        (!term ||
          r.employee.name.toLowerCase().includes(term) ||
          (r.employee.empCode ?? '').toLowerCase().includes(term) ||
          r.documentNumber.toLowerCase().includes(term) ||
          r.leaveType.toLowerCase().includes(term)) &&
        (!type || r.transactionType === type) &&
        (!unit || r.division === unit || r.department === unit) &&
        (!level || String(r.progress.currentLevelNo ?? '') === level) &&
        (!from || (r.submittedDate ?? r.createdDate).slice(0, 10) >= from),
    );
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loadFailed.set(false);
    forkJoin({ inbox: this.workspace.inbox(), team: this.workspace.team() }).subscribe({
      next: ({ inbox, team }) => {
        this.inbox.set(inbox);
        this.team.set(team);
        if (!this.tabs().some((t) => t.id === this.tab())) {
          this.tab.set('action');
        }
      },
      error: () => this.loadFailed.set(true),
    });
  }

  protected select(tab: InboxTab): void {
    this.tab.set(tab);
    void this.router.navigate([], { queryParams: { tab: tab === 'action' ? null : tab }, replaceUrl: true });
  }

  protected exceptionsOf(item: TransactionListItem): InboxExceptionItem[] {
    return (this.inbox()?.exceptions ?? []).filter((e) => e.transaction.documentNumber === item.documentNumber);
  }

  protected period(item: TransactionListItem): string {
    return periodText(item, formatIsoDate);
  }

  protected open(item: TransactionListItem): void {
    void this.router.navigate(['/leave/leave-management/transactions', item.transactionType, item.id]);
  }

  protected clear(): void {
    this.search.set('');
    this.type.set('');
    this.department.set('');
    this.level.set('');
    this.from.set(null);
  }
}
