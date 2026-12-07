import { Component } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';

/** Shown when the signed-in user holds none of the Platinum Leave page permissions (Sys_Permission 3300-3308). */
@Component({
  selector: 'app-no-access',
  imports: [MatIconModule],
  template: `
    <div class="form-card">
      <div class="empty-state">
        <mat-icon>lock</mat-icon>
        <span class="empty-title">You do not have access to Platinum Leave yet</span>
        <span class="empty-desc">
          Ask your system administrator to give one of your roles a Platinum Leave permission on the EMS role
          screen (Payroll module), for example <b>Platinum Leave - Request Leave (Self-Service)</b>. Then sign out and
          sign in again.
        </span>
      </div>
    </div>
  `,
})
export class NoAccessPage {}
