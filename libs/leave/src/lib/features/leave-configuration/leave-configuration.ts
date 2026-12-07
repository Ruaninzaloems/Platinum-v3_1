import { Component, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

import { LeaveAuthService } from '../../core/leave-auth.service';
import { Permission } from '../../core/auth/permissions';
import { LegacyConversionService } from './legacy-conversion/legacy-conversion.service';

const TABS = [
  { link: 'setup', label: 'Setup', permission: Permission.LeaveSetup },
  { link: 'types', label: 'Leave Types', permission: Permission.LeaveTypes },
  { link: 'schemes', label: 'Leave Schemes', permission: Permission.LeaveSchemes },
  { link: 'reasons', label: 'Reasons for Leave', permission: Permission.LeaveReasons },
  { link: 'holidays', label: 'Public Holidays', permission: Permission.PublicHolidays },
  { link: 'permissions', label: 'Permissions', permission: Permission.PermissionMaintenance },
];

/** The one-off legacy conversion creates Leave Types and Schemes, so it needs both permissions. */
const CONVERSION_TAB = { link: 'legacy-conversion', label: 'Legacy Conversion' };

/**
 * Configuration › Leave. Each tab is a child route; only the tabs the user may open are shown. The Legacy Conversion
 * tab appears only while the conversion is available (Leave Setup configured, no V2 Leave Types or Schemes yet).
 */
@Component({
  selector: 'app-leave-configuration',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <header class="page-header">
      <div class="page-header-text">
        <h1 class="page-title">Leave Configuration</h1>
        <p class="page-subtitle">
          Configure global leave settings, leave types, leave schemes, reasons for leave and public
          holidays. Approvals are configured under Leave Approvals.
        </p>
      </div>
    </header>

    <nav class="tabs" aria-label="Leave configuration">
      @for (tab of tabs(); track tab.link) {
        <a class="tab" [routerLink]="tab.link" routerLinkActive="active" ariaCurrentWhenActive="page">{{ tab.label }}</a>
      }
    </nav>

    <router-outlet />
  `,
})
export class LeaveConfigurationPage {
  private readonly auth = inject(LeaveAuthService);
  private readonly conversion = inject(LegacyConversionService);

  private readonly mayConvert = computed(
    () => this.auth.permissions().has(Permission.LeaveTypes) && this.auth.permissions().has(Permission.LeaveSchemes),
  );

  protected readonly tabs = computed(() => {
    const tabs: { link: string; label: string }[] = TABS.filter((tab) => this.auth.permissions().has(tab.permission));
    if (this.mayConvert() && this.conversion.available()) {
      // Right after Setup: converting is the first step once Leave Setup is saved.
      const setup = tabs.findIndex((tab) => tab.link === 'setup');
      tabs.splice(setup + 1, 0, CONVERSION_TAB);
    }

    return tabs;
  });

  constructor() {
    if (this.mayConvert()) {
      this.conversion.refreshAvailability();
    }
  }
}
