import { Routes } from '@angular/router';
import { NotFoundComponent } from './features/not-found/not-found.component';
import { moduleGuard } from './core/module.guard';

export const routes: Routes = [
  // Login is disabled — every visitor lands directly inside the shell with
  // an auto-created local admin session. The legacy /login and
  // /supplier-login URLs redirect to the dashboard so old links keep working.
  { path: 'login', loadComponent: () => import('./features/login/login.component').then(m => m.LoginComponent) },
  // Dedicated popup redirect page for MSAL — must stay outside the shell so no
  // navigation or handleRedirectPromise() fires, allowing the main window to
  // read the auth code from the popup URL and close it automatically.
  { path: 'auth-redirect', loadComponent: () => import('./features/auth-redirect/auth-redirect.component').then(m => m.AuthRedirectComponent) },
  { path: 'supplier-login', redirectTo: 'dashboard', pathMatch: 'full' },
  {
    path: '',
    loadComponent: () => import('./layout/shell.component').then(m => m.ShellComponent),
    children: [
      { path: 'pos-view', redirectTo: 'pos', pathMatch: 'full' },
      { path: 'scm-view', redirectTo: 'scm', pathMatch: 'full' },
      { path: 'payroll-view', redirectTo: 'payroll', pathMatch: 'full' },
      { path: 'idp-view', redirectTo: 'idp', pathMatch: 'full' },
      { path: 'insights-view', redirectTo: 'ins', pathMatch: 'full' },
      { path: 'budget-view', redirectTo: 'budget', pathMatch: 'full' },
      { path: 'afs-view', redirectTo: 'afs', pathMatch: 'full' },
      // Legacy /<module>-app/** URLs (from the old standalone-app era) → new module paths.
      // The `**` wildcard matches arbitrary remaining segments so /idp-app/foo/bar/baz redirects too.
      { path: 'pos-app', redirectTo: 'pos', pathMatch: 'full' },
      { path: 'pos-app/**', redirectTo: 'pos' },
      { path: 'scm-app', redirectTo: 'scm', pathMatch: 'full' },
      { path: 'scm-app/**', redirectTo: 'scm' },
      { path: 'payroll-app', redirectTo: 'payroll', pathMatch: 'full' },
      { path: 'payroll-app/**', redirectTo: 'payroll' },
      { path: 'idp-app', redirectTo: 'idp', pathMatch: 'full' },
      { path: 'idp-app/**', redirectTo: 'idp' },
      { path: 'insights-app', redirectTo: 'ins', pathMatch: 'full' },
      { path: 'insights-app/**', redirectTo: 'ins' },
      { path: 'budget-app', redirectTo: 'budget', pathMatch: 'full' },
      { path: 'budget-app/**', redirectTo: 'budget' },
      { path: 'afs-app', redirectTo: 'afs', pathMatch: 'full' },
      { path: 'afs-app/**', redirectTo: 'afs' },
      { path: 'overtime-app', redirectTo: 'overtime', pathMatch: 'full' },
      { path: 'overtime-app/**', redirectTo: 'overtime' },
      { path: 'leave-app', redirectTo: 'leave', pathMatch: 'full' },
      { path: 'leave-app/**', redirectTo: 'leave' },
      { path: 'dashboard', loadComponent: () => import('./features/dashboard/dashboard.component').then(m => m.DashboardComponent) },
      { path: 'assets', canMatch: [moduleGuard('assets')], loadChildren: () => import('@platinumv3/assets').then(m => m.ASSETS_ROUTES) },
      { path: 'scm', canMatch: [moduleGuard('scm')], loadChildren: () => import('@platinumv3/scm').then(m => m.SCM_ROUTES) },
      { path: 'pos', canMatch: [moduleGuard('pos')], loadChildren: () => import('@platinumv3/pos').then(m => m.POS_ROUTES) },
      { path: 'payroll', canMatch: [moduleGuard('payroll')], loadChildren: () => import('@platinumv3/payroll').then(m => m.PAYROLL_ROUTES) },
      { path: 'idp', canMatch: [moduleGuard('idp')], loadChildren: () => import('@platinumv3/idp').then(m => m.IDP_ROUTES) },
      { path: 'budget', canMatch: [moduleGuard('budget')], loadChildren: () => import('@platinumv3/budget').then(m => m.BUDGET_ROUTES) },
      { path: 'afs', canMatch: [moduleGuard('afs')], loadChildren: () => import('@platinumv3/afs').then(m => m.AFS_ROUTES) },
      { path: 'ins', canMatch: [moduleGuard('insights')], loadChildren: () => import('@platinumv3/ins').then(m => m.INS_ROUTES) },
      { path: 'overtime', canMatch: [moduleGuard('overtime')], loadChildren: () => import('@platinumv3/overtime').then(m => m.OVERTIME_ROUTES) },
      { path: 'leave', canMatch: [moduleGuard('leave')], loadChildren: () => import('@platinumv3/leave').then(m => m.LEAVE_ROUTES) },
      { path: 'sharepoint', canMatch: [moduleGuard('sharepoint')], loadComponent: () => import('./features/sharepoint/sharepoint.component').then(m => m.SharepointComponent) },
      { path: 'sharepoint/uat-assets', canMatch: [moduleGuard('sharepoint')], loadComponent: () => import('./features/sharepoint/uat-assets.component').then(m => m.UatAssetsComponent) },
      { path: 'sharepoint/uat-overtime', canMatch: [moduleGuard('sharepoint')], loadComponent: () => import('./features/sharepoint/uat-overtime.component').then(m => m.UatOvertimeComponent) },
      { path: 'admin-settings', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/admin-settings.component').then(m => m.AdminSettingsComponent) },
      { path: 'admin-settings/access-management', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/access-management.component').then(m => m.AccessManagementComponent) },
      { path: 'admin-settings/user-roles', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/user-roles-admin.component').then(m => m.UserRolesAdminComponent) },
      { path: 'admin-settings/:module', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/admin-settings.component').then(m => m.AdminSettingsComponent) },
      { path: 'settings', redirectTo: 'settings/access-management', pathMatch: 'full' },
      { path: 'settings/access-management', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/access-management.component').then(m => m.AccessManagementComponent) },
      { path: 'settings/user-roles', canMatch: [moduleGuard('admin')], loadComponent: () => import('./features/admin/user-roles-admin.component').then(m => m.UserRolesAdminComponent) },
      { path: '', redirectTo: 'dashboard', pathMatch: 'full' },
      { path: '**', component: NotFoundComponent }
    ]
  },
  { path: '**', component: NotFoundComponent }
];
