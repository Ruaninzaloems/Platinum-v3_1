import { Component, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

import { LeaveAuthService } from '../../core/leave-auth.service';
import { Permission } from '../../core/auth/permissions';

const TABS = [
  { link: 'setup', label: 'Setup', permission: Permission.LeaveSetup },
  { link: 'positions', label: 'Position Approvals', permission: Permission.PositionApprovals },
  { link: 'workflows', label: 'Approval Workflows', permission: Permission.LeaveSetup },
];

/** Configuration › Leave Approvals. Each tab is a child route; only the tabs the user may open are shown. */
@Component({
  selector: 'app-leave-approvals',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <header class="page-header">
      <div class="page-header-text">
        <h1 class="page-title">Leave Approvals</h1>
        <p class="page-subtitle">
          Configure the Leave Master Approver, how each transaction type is approved, the positions that approve leave
          and the approval workflows.
        </p>
      </div>
    </header>

    <nav class="tabs" aria-label="Leave approvals">
      @for (tab of tabs(); track tab.link) {
        <a class="tab" [routerLink]="tab.link" routerLinkActive="active" ariaCurrentWhenActive="page">{{ tab.label }}</a>
      }
    </nav>

    <router-outlet />
  `,
})
export class LeaveApprovalsPage {
  private readonly auth = inject(LeaveAuthService);

  protected readonly tabs = computed(() => TABS.filter((tab) => this.auth.permissions().has(tab.permission)));
}
