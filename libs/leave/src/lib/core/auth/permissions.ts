import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of } from 'rxjs';

import { LeaveAuthService } from '../leave-auth.service';

/** Platinum Leave permissions (dbo.Sys_Permission 3300-3316), granted to roles in EMS or on Leave > Permissions. */
export const Permission = {
  LeaveSetup: 3300,
  LeaveTypes: 3301,
  LeaveSchemes: 3302,
  LeaveReasons: 3303,
  PublicHolidays: 3304,
  CaptureLeave: 3305,
  SelfService: 3306,
  EmployeeSchemes: 3307,
  LeaveCalendar: 3308,
  LeaveAdjustments: 3309,
  /** Control on the Leave Adjustments page: capture and cancel Opening Balances. */
  OpeningBalances: 3310,
  /** Position Approval Setup: Leave roles on positions, shared reporting lines and acting appointments. */
  PositionApprovals: 3311,
  /** Leave Permissions tab: grant these permissions to roles. Only held while Leave Setup allows it. */
  PermissionMaintenance: 3312,
  /** Accrual Runs: preview and process leave accruals for final payroll runs. */
  AccrualRuns: 3313,
  /** Reports > Leave Register: balances and approved leave per employee for a date range. */
  LeaveRegister: 3314,
  SchemeChanges: 3315,
  /** Reports > Captured Leave Transactions, Leave Transaction Status, Leave Taken, Leave Taken on a Monday, Leave Balance. */
  LeaveReports: 3316,
} as const;

/** Pages in menu order; the first one the user may open is their home page. */
export const PAGES: { url: string; permission: number }[] = [
  { url: '/leave/leave-management/my-leave', permission: Permission.SelfService },
  { url: '/leave/leave-management/capture', permission: Permission.CaptureLeave },
  { url: '/leave/leave-management/calendar', permission: Permission.LeaveCalendar },
  { url: '/leave/leave-management/adjustments', permission: Permission.LeaveAdjustments },
  { url: '/leave/leave-management/employee-schemes', permission: Permission.EmployeeSchemes },
  { url: '/leave/leave-management/accrual-runs', permission: Permission.AccrualRuns },
  { url: '/leave/reports/leave-register', permission: Permission.LeaveRegister },
  { url: '/leave/reports/leave-taken', permission: Permission.LeaveReports },
  { url: '/leave/configuration/leave/setup', permission: Permission.LeaveSetup },
  { url: '/leave/configuration/leave/types', permission: Permission.LeaveTypes },
  { url: '/leave/configuration/leave/schemes', permission: Permission.LeaveSchemes },
  { url: '/leave/configuration/leave/reasons', permission: Permission.LeaveReasons },
  { url: '/leave/configuration/leave/holidays', permission: Permission.PublicHolidays },
  { url: '/leave/configuration/leave/permissions', permission: Permission.PermissionMaintenance },
  { url: '/leave/configuration/approvals/setup', permission: Permission.LeaveSetup },
  { url: '/leave/configuration/approvals/positions', permission: Permission.PositionApprovals },
];

export const NO_ACCESS_URL = '/leave/no-access';

/** The Leave Dashboard: every signed-in user's landing page (its sections follow the user's data and positions). */
export const HOME_URL = '/leave/dashboard';

/**
 * Without a prefix: the dashboard, which every signed-in user may open. With a section prefix (e.g.
 * "/leave/configuration/leave"): the first page of that section the user may open, or the no-access page.
 */
export function homeUrl(granted: ReadonlySet<number>, prefix = ''): string {
  if (!prefix) {
    return HOME_URL;
  }
  return PAGES.find((page) => page.url.startsWith(prefix) && granted.has(page.permission))?.url ?? NO_ACCESS_URL;
}

/** Only users holding `permission` (or any one of several); others go to their first allowed page. The API enforces the same rule. */
export function permissionGuard(...permissions: number[]): CanActivateFn {
  return () => {
    const auth = inject(LeaveAuthService);
    const router = inject(Router);
    return auth.ensureLoaded().pipe(
      map(() => (permissions.some((permission) => auth.has(permission)) ? true : router.parseUrl(homeUrl(auth.permissions())))),
      catchError(() => of(router.parseUrl(HOME_URL))),
    );
  };
}

/** Sends "/" (or a section such as "/leave/configuration/leave") to the first page the user may open there. */
export function homeRedirect(prefix = ''): CanActivateFn {
  return () => {
    const auth = inject(LeaveAuthService);
    const router = inject(Router);
    return auth.ensureLoaded().pipe(
      map(() => {
        const inSection = homeUrl(auth.permissions(), prefix);
        return router.parseUrl(inSection === NO_ACCESS_URL ? homeUrl(auth.permissions()) : inSection);
      }),
      catchError(() => of(router.parseUrl(HOME_URL))),
    );
  };
}
