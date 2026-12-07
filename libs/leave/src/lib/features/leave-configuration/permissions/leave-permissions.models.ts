/** Contracts of /api/leave/permissions (Configuration › Leave › Permissions, 3312). */

/** A Platinum Leave permission (Sys_Permission 3300-3399). */
export interface LeavePermission {
  id: number;
  name: string;
  description: string | null;
  enabled: boolean;
}

/** An EMS role with the Platinum Leave permissions it holds. */
export interface RoleGrants {
  roleId: number;
  description: string;
  enabled: boolean;
  /** Users holding the role (expired delegations excluded). */
  userCount: number;
  granted: number[];
}

export interface PermissionMatrix {
  permissions: LeavePermission[];
  roles: RoleGrants[];
}

/** One role in a save: `expected` is what the page loaded (a role changed since then is refused). */
export interface RoleGrantsChange {
  roleId: number;
  expected: number[];
  granted: number[];
}

export interface RoleMember {
  userId: number;
  userName: string;
  displayName: string;
  delegationStart: string | null;
  delegationExpiry: string | null;
}

export type RolePermissionChangeType = 'Granted' | 'Revoked';

export interface RolePermissionChange {
  id: number;
  roleId: number;
  roleDescription: string;
  permissionId: number;
  changeType: RolePermissionChangeType;
  changedBy: number;
  changedByName: string | null;
  changedDate: string;
}

/** Column headings; the full EMS name is the tooltip. */
const SHORT_LABELS: Record<number, string> = {
  3300: 'Leave Setup',
  3301: 'Leave Types',
  3302: 'Leave Schemes',
  3303: 'Reasons',
  3304: 'Public Holidays',
  3305: 'Capture Leave (HR)',
  3306: 'Self-Service',
  3307: 'Employee Schemes',
  3308: 'Leave Calendar',
  3309: 'Adjustments',
  3310: 'Opening Balances',
  3311: 'Position Approvals',
  3312: 'Leave Permissions',
  3313: 'Accrual Runs',
};

export function permissionLabel(permission: { id: number; name: string }): string {
  return SHORT_LABELS[permission.id] ?? permission.name.replace(/^Platinum Leave\s*-\s*/i, '');
}
