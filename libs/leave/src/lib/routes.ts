import { DateAdapter, MAT_DATE_LOCALE, provideNativeDateAdapter } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { Routes } from '@angular/router';

import { Permission, permissionGuard, homeRedirect } from './core/auth/permissions';
import { DayFirstDateAdapter } from './core/dates';

/** Reports: path (= the API's report key) and title. */
const LEAVE_REPORT_ROUTES: [string, string][] = [
  ['captured-transactions', 'Captured Leave Transactions'],
  ['transaction-status', 'Leave Transaction Status'],
  ['leave-taken', 'Leave Taken'],
  ['leave-taken-on-monday', 'Leave Taken on a Monday'],
  ['leave-balance', 'Leave Balance'],
];

/**
 * Monorepo routes for the Leave module, loaded lazily under /leave by the shell's app.routes.ts.
 * Mirrors the standalone's app.routes.ts children (without the login route, auth/guest guards,
 * and Shell wrapper — the monorepo shell provides those).
 */
const LEAVE_PAGES: Routes = [
  { path: '', pathMatch: 'full', canActivate: [homeRedirect()], children: [] },
  {
    path: 'dashboard',
    data: { breadcrumb: 'Dashboard' },
    title: 'Dashboard | Platinum Leave',
    loadComponent: () => import('./features/workspace/dashboard').then((m) => m.LeaveDashboardPage),
  },
  {
    path: 'no-access',
    title: 'No access | Platinum Leave',
    loadComponent: () => import('./features/no-access/no-access').then((m) => m.NoAccessPage),
  },
  {
    path: 'configuration',
    data: { breadcrumb: 'Configuration' },
    children: [
      {
        path: 'leave',
        data: { breadcrumb: 'Leave' },
        loadComponent: () =>
          import('./features/leave-configuration/leave-configuration').then(
            (m) => m.LeaveConfigurationPage,
          ),
        children: [
          { path: '', pathMatch: 'full', canActivate: [homeRedirect('/leave/configuration/leave')], children: [] },
          {
            path: 'setup',
            canActivate: [permissionGuard(Permission.LeaveSetup)],
            data: { breadcrumb: 'Setup' },
            title: 'Leave Setup | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-configuration/setup/leave-setup').then(
                (m) => m.LeaveSetupPage,
              ),
          },
          {
            path: 'types',
            canActivate: [permissionGuard(Permission.LeaveTypes)],
            data: { breadcrumb: 'Leave Types' },
            children: [
              {
                path: '',
                title: 'Leave Types | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/types/leave-type-list').then(
                    (m) => m.LeaveTypeListPage,
                  ),
              },
              {
                path: 'new',
                data: { breadcrumb: 'New' },
                title: 'New Leave Type | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/types/leave-type-editor').then(
                    (m) => m.LeaveTypeEditorPage,
                  ),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Details' },
                title: 'Leave Type | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/types/leave-type-editor').then(
                    (m) => m.LeaveTypeEditorPage,
                  ),
              },
            ],
          },
          {
            path: 'schemes',
            canActivate: [permissionGuard(Permission.LeaveSchemes)],
            data: { breadcrumb: 'Leave Schemes' },
            children: [
              {
                path: '',
                title: 'Leave Schemes | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/schemes/leave-scheme-list').then(
                    (m) => m.LeaveSchemeListPage,
                  ),
              },
              {
                path: 'new',
                data: { breadcrumb: 'New' },
                title: 'New Leave Scheme | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/schemes/leave-scheme-editor').then(
                    (m) => m.LeaveSchemeEditorPage,
                  ),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Details' },
                title: 'Leave Scheme | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/schemes/leave-scheme-editor').then(
                    (m) => m.LeaveSchemeEditorPage,
                  ),
              },
            ],
          },
          {
            path: 'reasons',
            canActivate: [permissionGuard(Permission.LeaveReasons)],
            data: { breadcrumb: 'Reasons for Leave' },
            children: [
              {
                path: '',
                title: 'Reasons for Leave | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/reasons/leave-reason-list').then(
                    (m) => m.LeaveReasonListPage,
                  ),
              },
              {
                path: 'new',
                data: { breadcrumb: 'New' },
                title: 'New Reason for Leave | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/reasons/leave-reason-editor').then(
                    (m) => m.LeaveReasonEditorPage,
                  ),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Details' },
                title: 'Reason for Leave | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/reasons/leave-reason-editor').then(
                    (m) => m.LeaveReasonEditorPage,
                  ),
              },
            ],
          },
          {
            path: 'holidays',
            canActivate: [permissionGuard(Permission.PublicHolidays)],
            data: { breadcrumb: 'Public Holidays' },
            children: [
              {
                path: '',
                title: 'Public Holidays | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/holidays/public-holiday-list').then(
                    (m) => m.PublicHolidayListPage,
                  ),
              },
              {
                path: 'new',
                data: { breadcrumb: 'New' },
                title: 'New Public Holiday | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/holidays/public-holiday-editor').then(
                    (m) => m.PublicHolidayEditorPage,
                  ),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Details' },
                title: 'Public Holiday | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/holidays/public-holiday-editor').then(
                    (m) => m.PublicHolidayEditorPage,
                  ),
              },
            ],
          },
          {
            path: 'permissions',
            canActivate: [permissionGuard(Permission.PermissionMaintenance)],
            data: { breadcrumb: 'Permissions' },
            title: 'Leave Permissions | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-configuration/permissions/leave-permissions').then(
                (m) => m.LeavePermissionsPage,
              ),
          },
          {
            path: 'legacy-conversion',
            canActivate: [permissionGuard(Permission.LeaveTypes), permissionGuard(Permission.LeaveSchemes)],
            data: { breadcrumb: 'Legacy Conversion' },
            title: 'Legacy Conversion | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-configuration/legacy-conversion/legacy-conversion').then(
                (m) => m.LegacyConversionPage,
              ),
          },
        ],
      },
      {
        path: 'approvals',
        data: { breadcrumb: 'Leave Approvals' },
        loadComponent: () =>
          import('./features/leave-configuration/leave-approvals').then((m) => m.LeaveApprovalsPage),
        children: [
          { path: '', pathMatch: 'full', canActivate: [homeRedirect('/leave/configuration/approvals')], children: [] },
          {
            path: 'setup',
            canActivate: [permissionGuard(Permission.LeaveSetup)],
            data: { breadcrumb: 'Setup' },
            title: 'Approval Setup | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-configuration/approval-setup/approval-setup').then(
                (m) => m.ApprovalSetupPage,
              ),
          },
          {
            path: 'workflows',
            canActivate: [permissionGuard(Permission.LeaveSetup)],
            data: { breadcrumb: 'Approval Workflows' },
            children: [
              {
                path: '',
                title: 'Approval Workflows | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/approval-workflows/approval-workflow-list'
                  ).then((m) => m.ApprovalWorkflowListPage),
              },
              {
                path: 'new',
                data: { breadcrumb: 'New Workflow' },
                title: 'New Approval Workflow | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/approval-workflows/approval-workflow-editor'
                  ).then((m) => m.ApprovalWorkflowEditorPage),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Workflow' },
                title: 'Approval Workflow | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/approval-workflows/approval-workflow-editor'
                  ).then((m) => m.ApprovalWorkflowEditorPage),
              },
            ],
          },
          {
            path: 'positions',
            canActivate: [permissionGuard(Permission.PositionApprovals)],
            data: { breadcrumb: 'Position Approvals' },
            children: [
              {
                path: '',
                title: 'Position Approval Setup | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/position-approvals/position-approval-list'
                  ).then((m) => m.PositionApprovalListPage),
              },
              {
                path: 'tree',
                data: { breadcrumb: 'Approval Tree' },
                title: 'Approval Tree | Platinum Leave',
                loadComponent: () =>
                  import('./features/leave-configuration/position-approvals/position-tree').then(
                    (m) => m.PositionTreePage,
                  ),
              },
              {
                path: 'exceptions',
                data: { breadcrumb: 'Configuration Exceptions' },
                title: 'Configuration Exceptions | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/position-approvals/position-exceptions'
                  ).then((m) => m.PositionExceptionsPage),
              },
              {
                path: ':id',
                data: { breadcrumb: 'Position' },
                title: 'Position Approval Setup | Platinum Leave',
                loadComponent: () =>
                  import(
                    './features/leave-configuration/position-approvals/position-approval-detail'
                  ).then((m) => m.PositionApprovalDetailPage),
              },
            ],
          },
        ],
      },
    ],
  },
  {
    path: 'leave-management',
    data: { breadcrumb: 'Leave Management' },
    children: [
      { path: '', pathMatch: 'full', canActivate: [homeRedirect('/leave/leave-management')], children: [] },
      {
        path: 'approvals',
        data: { breadcrumb: 'My Approvals' },
        title: 'My Approvals | Platinum Leave',
        loadComponent: () => import('./features/workspace/approvals-inbox').then((m) => m.ApprovalsInboxPage),
      },
      {
        path: 'transactions/:type/:id',
        data: { breadcrumb: 'Transaction' },
        title: 'Leave Transaction | Platinum Leave',
        loadComponent: () => import('./features/workspace/transaction-detail').then((m) => m.TransactionDetailPage),
      },
      {
        path: 'capture',
        canActivate: [permissionGuard(Permission.CaptureLeave)],
        data: { breadcrumb: 'Capture Leave (HR)', mode: 'hr' },
        children: [
          {
            path: '',
            title: 'Capture Leave (HR) | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-list').then(
                (m) => m.LeaveRequestListPage,
              ),
          },
          {
            path: 'new',
            data: { breadcrumb: 'New' },
            title: 'Capture Leave (HR) | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-editor').then(
                (m) => m.LeaveRequestEditorPage,
              ),
          },
          {
            path: ':id',
            data: { breadcrumb: 'Leave Request' },
            title: 'Leave Request | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-editor').then(
                (m) => m.LeaveRequestEditorPage,
              ),
          },
        ],
      },
      {
        path: 'my-leave',
        canActivate: [permissionGuard(Permission.SelfService)],
        data: { breadcrumb: 'Request Leave (Self-Service)', mode: 'self' },
        children: [
          {
            path: '',
            title: 'Request Leave (Self-Service) | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-list').then(
                (m) => m.LeaveRequestListPage,
              ),
          },
          {
            path: 'new',
            data: { breadcrumb: 'New' },
            title: 'Request Leave (Self-Service) | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-editor').then(
                (m) => m.LeaveRequestEditorPage,
              ),
          },
          {
            path: ':id',
            data: { breadcrumb: 'Leave Request' },
            title: 'Leave Request | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-requests/leave-request-editor').then(
                (m) => m.LeaveRequestEditorPage,
              ),
          },
        ],
      },
      {
        path: 'bulk-upload',
        canActivate: [permissionGuard(Permission.CaptureLeave, Permission.LeaveAdjustments)],
        data: { breadcrumb: 'Bulk Upload' },
        title: 'Bulk Upload | Platinum Leave',
        loadComponent: () => import('./features/leave-management/bulk-upload/bulk-upload').then((m) => m.BulkUploadPage),
      },
      {
        path: 'accrual-runs',
        canActivate: [permissionGuard(Permission.AccrualRuns)],
        data: { breadcrumb: 'Accrual Runs' },
        title: 'Accrual Runs | Platinum Leave',
        loadComponent: () => import('./features/leave-management/accrual-runs/accrual-runs').then((m) => m.AccrualRunsPage),
      },
      {
        path: 'my-calendar',
        canActivate: [permissionGuard(Permission.SelfService)],
        data: { breadcrumb: 'My Calendar' },
        title: 'My Calendar | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/my-calendar/my-calendar').then((m) => m.MyCalendarPage),
      },
      {
        path: 'calendar',
        canActivate: [permissionGuard(Permission.LeaveCalendar)],
        data: { breadcrumb: 'Leave Calendar' },
        title: 'Leave Calendar | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/leave-calendar/leave-calendar').then((m) => m.LeaveCalendarPage),
      },
      {
        path: 'adjustments',
        canActivate: [permissionGuard(Permission.LeaveAdjustments)],
        data: { breadcrumb: 'Leave Adjustments' },
        children: [
          {
            path: '',
            title: 'Leave Adjustments | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-adjustments/leave-adjustment-list').then(
                (m) => m.LeaveAdjustmentListPage,
              ),
          },
          {
            path: 'new',
            data: { breadcrumb: 'New' },
            title: 'New Leave Adjustment | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-adjustments/leave-adjustment-editor').then(
                (m) => m.LeaveAdjustmentEditorPage,
              ),
          },
          {
            path: ':id',
            data: { breadcrumb: 'Adjustment' },
            title: 'Leave Adjustment | Platinum Leave',
            loadComponent: () =>
              import('./features/leave-management/leave-adjustments/leave-adjustment-editor').then(
                (m) => m.LeaveAdjustmentEditorPage,
              ),
          },
        ],
      },
      {
        path: 'employee-schemes',
        canActivate: [permissionGuard(Permission.EmployeeSchemes)],
        data: { breadcrumb: 'Employee Leave Schemes' },
        title: 'Employee Leave Schemes | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/employee-schemes/employee-schemes').then(
            (m) => m.EmployeeSchemesPage,
          ),
      },
      {
        path: 'employee-schemes/import',
        canActivate: [permissionGuard(Permission.EmployeeSchemes)],
        data: { breadcrumb: 'Import' },
        title: 'Import Employee Leave Schemes | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/employee-schemes/employee-scheme-import').then(
            (m) => m.EmployeeSchemeImportPage,
          ),
      },
      {
        path: 'employee-schemes/legacy',
        canActivate: [permissionGuard(Permission.EmployeeSchemes)],
        data: { breadcrumb: 'Convert from legacy' },
        title: 'Convert Employees from Legacy Leave | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/employee-schemes/employee-legacy-conversion').then(
            (m) => m.EmployeeLegacyConversionPage,
          ),
      },
      {
        path: 'employee-schemes/:id',
        canActivate: [permissionGuard(Permission.EmployeeSchemes)],
        data: { breadcrumb: 'Employee' },
        title: 'Employee Leave Scheme | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/employee-schemes/employee-assignment-page').then(
            (m) => m.EmployeeAssignmentPage,
          ),
      },
      {
        path: 'scheme-changes',
        canActivate: [permissionGuard(Permission.SchemeChanges)],
        data: { breadcrumb: 'Scheme Changes' },
        title: 'Scheme Changes | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/scheme-changes/scheme-changes-list').then((m) => m.SchemeChangesList),
      },
      {
        path: 'scheme-changes/new/:employeeId',
        canActivate: [permissionGuard(Permission.SchemeChanges)],
        data: { breadcrumb: 'Change Scheme' },
        title: 'Change Scheme | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/scheme-changes/scheme-change-page').then((m) => m.SchemeChangePage),
      },
      {
        path: 'scheme-changes/:id',
        canActivate: [permissionGuard(Permission.SchemeChanges)],
        data: { breadcrumb: 'Scheme Change' },
        title: 'Scheme Change | Platinum Leave',
        loadComponent: () =>
          import('./features/leave-management/scheme-changes/scheme-change-page').then((m) => m.SchemeChangePage),
      },
    ],
  },
  {
    path: 'reports',
    data: { breadcrumb: 'Reports' },
    children: [
      { path: '', pathMatch: 'full', canActivate: [homeRedirect('/leave/reports')], children: [] },
      {
        path: 'leave-register',
        canActivate: [permissionGuard(Permission.LeaveRegister)],
        data: { breadcrumb: 'Leave Register' },
        title: 'Leave Register | Platinum Leave',
        loadComponent: () => import('./features/reports/leave-register/leave-register').then((m) => m.LeaveRegisterPage),
      },
      ...LEAVE_REPORT_ROUTES.map(([path, title]) => ({
        path,
        canActivate: [permissionGuard(Permission.LeaveReports)],
        data: { breadcrumb: title, report: path },
        title: `${title} | Platinum Leave`,
        loadComponent: () => import('./features/reports/leave-reports/leave-report-page').then((m) => m.LeaveReportPage),
      })),
    ],
  },
  {
    path: 'system/status',
    data: { breadcrumb: 'System Status' },
    title: 'System Status | Platinum Leave',
    loadComponent: () =>
      import('./features/system-status/system-status').then((m) => m.SystemStatusPage),
  },
];

/**
 * MONOREPO-ONLY: the date providers the standalone registers in its app.config.ts. Without them every
 * screen with a date field fails to render. MatDialog is provided here too, so that dialogs (which
 * otherwise use the root injector) see the same date adapter. Scoped to Leave, not the whole shell.
 */
export const LEAVE_ROUTES: Routes = [
  {
    path: '',
    providers: [
      provideNativeDateAdapter(),
      { provide: DateAdapter, useClass: DayFirstDateAdapter },
      { provide: MAT_DATE_LOCALE, useValue: 'en-GB' },
      MatDialog,
    ],
    children: LEAVE_PAGES,
  },
];
