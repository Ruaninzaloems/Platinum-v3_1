import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';

import { formatIsoDate, formatUnits } from '../leave-management/leave-requests/leave-requests.models';
import {
  DashboardView,
  ForfeitWarning,
  TRANSACTION_TYPE_SHORT,
  TransactionListItem,
  holdingText,
  periodText,
  toneClass,
} from './workspace.models';
import { WorkspaceService } from './workspace.service';

/**
 * The Leave Dashboard: the landing page for every signed-in user. Sections follow the user's own data, the positions
 * they hold and their permissions (the API decides): balances and own transactions for employees, "Awaiting my action"
 * for approvers, the team for managers, and approval exceptions for Leave Setup users and the Master Approver.
 */
@Component({
  selector: 'app-leave-dashboard',
  imports: [RouterLink, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './dashboard.html',
})
export class LeaveDashboardPage {
  private readonly workspace = inject(WorkspaceService);

  protected readonly view = signal<DashboardView | null>(null);
  protected readonly loadFailed = signal(false);
  /** The employee's leave that will be forfeited soon unless taken (cycle ends and carried units expiring). */
  protected readonly forfeitWarnings = signal<ForfeitWarning[]>([]);

  protected readonly toneClass = toneClass;
  protected readonly typeShort = TRANSACTION_TYPE_SHORT;
  protected readonly units = formatUnits;
  protected readonly date = formatIsoDate;
  protected readonly holding = holdingText;

  protected readonly greeting = computed(() => {
    const hour = new Date().getHours();
    const part = hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening';
    const first = this.view()?.me?.name.split(' ')[0];
    return first ? `${part}, ${first}` : part;
  });

  /** Approval sections appear only for users with approval responsibilities (or something waiting for them). */
  protected readonly showApprovals = computed(() => {
    const v = this.view();
    return !!v && (v.capabilities.holdsApprovalPosition || v.capabilities.isMasterApprover || v.awaitingMyActionCount > 0);
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loadFailed.set(false);
    this.workspace.dashboard().subscribe({
      next: (view) => {
        this.view.set(view);
        if (view.me) {
          // Leave Setup "Notification Forfeit Leave": a warning is optional, so a failure just shows none.
          this.workspace.forfeitWarnings().subscribe({
            next: (warnings) => this.forfeitWarnings.set(warnings),
            error: () => this.forfeitWarnings.set([]),
          });
        }
      },
      error: () => this.loadFailed.set(true),
    });
  }

  protected period(item: TransactionListItem): string {
    return periodText(item, formatIsoDate);
  }

  protected link(item: TransactionListItem): (string | number)[] {
    return ['/leave/leave-management/transactions', item.transactionType, item.id];
  }
}
