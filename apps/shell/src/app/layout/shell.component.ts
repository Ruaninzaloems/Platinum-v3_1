import { Component, signal, computed, Injector, OnInit, OnDestroy, isDevMode } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterOutlet, RouterLink, RouterLinkActive, NavigationEnd } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatMenuModule } from '@angular/material/menu';
import { MatBadgeModule } from '@angular/material/badge';
import { MatTooltipModule } from '@angular/material/tooltip';
import { AuthService } from '@platinumv3/shared/auth';
import { DatabaseToggleService, OrgSettingsService } from '@platinumv3/assets';
import { UserContextService, type MeDto } from '@platinumv3/overtime';
import { PinnedLibrariesService, type PinnedLibrary } from '../features/sharepoint/pinned-libraries.service';
import { ModuleConfigSyncService } from '../features/admin/module-config-sync.service';
import { filter, Subscription } from 'rxjs';

interface NavItem {
  label: string;
  icon: string;
  route: string;
  /** When set, the item is hidden unless the Overtime MeDto flag with this key is true. */
  flag?: keyof MeDto;
}

interface NavGroup {
  title: string;
  icon: string;
  items: { label: string; icon: string; route: string }[];
}

type InsightsNavEntry =
  | { kind: 'link'; label: string; icon: string; route: string }
  | { kind: 'group'; title: string; icon: string; items: { label: string; icon: string; route: string }[] };

interface BudgetSubGroup {
  label: string;
  icon: string;
  children: { label: string; icon: string; route: string }[];
}

interface BudgetNavGroup {
  title: string;
  icon: string;
  subGroups?: BudgetSubGroup[];
  items?: { label: string; icon: string; route: string }[];
}

type AppModule = 'home' | 'assets' | 'scm' | 'pos' | 'payroll' | 'idp' | 'insights' | 'budget' | 'afs' | 'overtime' | 'leave' | 'sharepoint' | 'admin' | 'settings';

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [CommonModule, RouterOutlet, RouterLink, RouterLinkActive, MatIconModule, MatButtonModule, MatMenuModule, MatBadgeModule, MatTooltipModule],
  template: `
    <div class="shell">
      <aside class="app-sidenav" [class.collapsed]="sidenavCollapsed() && activeModule() === 'assets'">
        <div class="sidenav-header">
          <a class="brand" routerLink="/dashboard" style="cursor:pointer;text-decoration:none;color:inherit" matTooltip="Go to main dashboard">
            <div class="brand-icon"><mat-icon>shield</mat-icon></div>
            @if (!sidenavCollapsed() || activeModule() !== 'assets') {
              <div>
                <div class="brand-name">PLATINUM
                  @if (activeModule() === 'scm') {
                    <span class="brand-module">SCM</span>
                  } @else if (activeModule() === 'pos') {
                    <span class="brand-module">POS</span>
                  } @else if (activeModule() === 'payroll') {
                    <span class="brand-module">Payroll</span>
                  } @else if (activeModule() === 'idp') {
                    <span class="brand-module">IDP</span>
                  } @else if (activeModule() === 'insights') {
                    <span class="brand-module">Performance</span>
                  } @else if (activeModule() === 'budget') {
                    <span class="brand-module">Budget</span>
                  } @else if (activeModule() === 'afs') {
                    <span class="brand-module">AFS</span>
                  } @else if (activeModule() === 'assets') {
                    <span class="brand-module">Assets</span>
                  } @else if (activeModule() === 'overtime') {
                    <span class="brand-module">Overtime</span>
                  } @else if (activeModule() === 'leave') {
                    <span class="brand-module">Leave</span>
                  } @else if (activeModule() === 'sharepoint') {
                    <span class="brand-module">SharePoint</span>
                  } @else if (activeModule() === 'admin') {
                    <span class="brand-module">Admin</span>
                  } @else if (activeModule() === 'settings') {
                    <span class="brand-module">Settings</span>
                  }
                </div>
              </div>
            }
          </a>
          @if (!sidenavCollapsed() || activeModule() !== 'assets') {
            <div class="module-grid">
              @if (canShowModule('assets')) {
                <button class="module-chip" [class.active]="activeModule() === 'assets'" (click)="setModule('assets')">
                  <mat-icon class="chip-icon">inventory_2</mat-icon><span>Assets</span>
                </button>
              }
              @if (canShowModule('scm')) {
                <button class="module-chip" [class.active]="activeModule() === 'scm'" (click)="setModule('scm')">
                  <mat-icon class="chip-icon">local_shipping</mat-icon><span>SCM</span>
                </button>
              }
              @if (canShowModule('pos')) {
                <button class="module-chip" [class.active]="activeModule() === 'pos'" (click)="setModule('pos')">
                  <mat-icon class="chip-icon">point_of_sale</mat-icon><span>POS</span>
                </button>
              }
              @if (canShowModule('payroll')) {
                <button class="module-chip" [class.active]="activeModule() === 'payroll'" (click)="setModule('payroll')">
                  <mat-icon class="chip-icon">payments</mat-icon><span>Payroll</span>
                </button>
              }
              @if (canShowModule('idp')) {
                <button class="module-chip" [class.active]="activeModule() === 'idp'" (click)="setModule('idp')">
                  <mat-icon class="chip-icon">assignment</mat-icon><span>IDP</span>
                </button>
              }
              @if (canShowModule('insights')) {
                <button class="module-chip" [class.active]="activeModule() === 'insights'" (click)="setModule('insights')">
                  <span>Performance</span>
                </button>
              }
              @if (canShowModule('budget')) {
                <button class="module-chip" [class.active]="activeModule() === 'budget'" (click)="setModule('budget')">
                  <mat-icon class="chip-icon">account_balance</mat-icon><span>Budget</span>
                </button>
              }
              @if (canShowModule('afs')) {
                <button class="module-chip" [class.active]="activeModule() === 'afs'" (click)="setModule('afs')">
                  <mat-icon class="chip-icon">description</mat-icon><span>AFS</span>
                </button>
              }
              @if (canShowModule('overtime')) {
                <button class="module-chip" [class.active]="activeModule() === 'overtime'" (click)="setModule('overtime')">
                  <mat-icon class="chip-icon">more_time</mat-icon><span>Overtime</span>
                </button>
              }
              @if (canShowModule('leave')) {
                <button class="module-chip" [class.active]="activeModule() === 'leave'" (click)="setModule('leave')">
                  <mat-icon class="chip-icon">event_note</mat-icon><span>Leave</span>
                </button>
              }
              @if (canShowModule('sharepoint')) {
                <button class="module-chip" [class.active]="activeModule() === 'sharepoint'" (click)="setModule('sharepoint')">
                  <mat-icon class="chip-icon">folder_open</mat-icon><span>SharePoint</span>
                </button>
              }
              @if (canShowModule('admin')) {
                <button class="module-chip" [class.active]="activeModule() === 'admin'" (click)="setModule('admin')">
                  <mat-icon class="chip-icon">admin_panel_settings</mat-icon><span>Admin</span>
                </button>
              }
              @if (canShowModule('settings')) {
                <button class="module-chip" [class.active]="activeModule() === 'settings'" (click)="setModule('settings')">
                  <mat-icon class="chip-icon">settings</mat-icon><span>Settings</span>
                </button>
              }
            </div>
          }
        </div>

        <nav class="nav-list" style="flex:1;overflow-y:auto;padding:8px">
          @if (activeModule() === 'assets') {
            @for (item of assetNavItems; track item.label) {
              <a class="nav-link" [routerLink]="item.route" routerLinkActive="active-link" [routerLinkActiveOptions]="{exact: item.route === '/assets/dashboard'}">
                <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                @if (!sidenavCollapsed()) { <span>{{item.label}}</span> }
              </a>
            }
          } @else if (activeModule() === 'scm') {
            <a class="nav-link" routerLink="/scm/dashboard" routerLinkActive="active-link">
              <mat-icon class="nav-icon">dashboard</mat-icon>
              <span>Dashboard</span>
            </a>
            @for (group of scmNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @for (item of group.items; track item.label) {
                      <a class="nav-link sub-item" [routerLink]="'/scm' + item.route" routerLinkActive="active-link">
                        <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                        <span>{{item.label}}</span>
                      </a>
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'pos') {
            <a class="nav-link" routerLink="/pos" routerLinkActive="active-link" [routerLinkActiveOptions]="{exact: true}" [matTooltip]="'Home'">
              <mat-icon class="nav-icon">home</mat-icon>
              <span>Home</span>
            </a>
            @for (group of posNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @for (item of group.items; track item.label) {
                      <a class="nav-link sub-item" [routerLink]="'/pos' + item.route" routerLinkActive="active-link">
                        <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                        <span>{{item.label}}</span>
                      </a>
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'payroll') {
            <a class="nav-link" routerLink="/payroll/dashboard" routerLinkActive="active-link">
              <mat-icon class="nav-icon">dashboard</mat-icon>
              <span>Dashboard</span>
            </a>
            <a class="nav-link" routerLink="/payroll/ess" routerLinkActive="active-link">
              <mat-icon class="nav-icon">badge</mat-icon>
              <span>Employee Self-Service</span>
            </a>
            <a class="nav-link" routerLink="/payroll/approvals" routerLinkActive="active-link">
              <mat-icon class="nav-icon">fact_check</mat-icon>
              <span>My Approvals</span>
            </a>
            @for (group of payrollNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @if (group.subGroups) {
                      @for (sub of group.subGroups; track sub.label) {
                        <div class="nav-sub-group">
                          <button class="nav-sub-group-header" (click)="toggleGroup(group.title + '/' + sub.label)">
                            <mat-icon class="nav-icon">{{sub.icon}}</mat-icon>
                            <span class="nav-sub-group-title">{{sub.label}}</span>
                            <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title + '/' + sub.label)">chevron_right</mat-icon>
                          </button>
                          @if (isGroupExpanded(group.title + '/' + sub.label)) {
                            <div class="nav-sub-group-items">
                              @for (child of sub.children; track child.label) {
                                <a class="nav-link sub-sub-item" [routerLink]="'/payroll' + child.route" routerLinkActive="active-link">
                                  <span>{{child.label}}</span>
                                </a>
                              }
                            </div>
                          }
                        </div>
                      }
                    }
                    @if (group.items) {
                      @for (item of group.items; track item.label) {
                        <a class="nav-link sub-item" [routerLink]="'/payroll' + item.route" routerLinkActive="active-link">
                          <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                          <span>{{item.label}}</span>
                        </a>
                      }
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'idp') {
            <a class="nav-link" routerLink="/idp/dashboard" routerLinkActive="active-link">
              <mat-icon class="nav-icon">dashboard</mat-icon>
              <span>Dashboard</span>
            </a>
            <a class="nav-link" routerLink="/idp/cycles" routerLinkActive="active-link">
              <mat-icon class="nav-icon">loop</mat-icon>
              <span>IDP Cycles</span>
            </a>
            @for (group of idpNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @for (item of group.items; track item.label) {
                      <a class="nav-link sub-item" [routerLink]="'/idp' + item.route" routerLinkActive="active-link">
                        <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                        <span>{{item.label}}</span>
                      </a>
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'insights') {
            @for (entry of insightsNav; track $index) {
              @if (entry.kind === 'link') {
                <a class="nav-link" [routerLink]="'/ins' + entry.route" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">{{entry.icon}}</mat-icon>
                  <span>{{entry.label}}</span>
                </a>
              } @else {
                <div class="nav-group">
                  <button class="nav-group-header" (click)="toggleGroup(entry.title)">
                    <mat-icon class="nav-icon">{{entry.icon}}</mat-icon>
                    <span class="nav-group-title">{{entry.title}}</span>
                    <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(entry.title)">chevron_right</mat-icon>
                  </button>
                  @if (isGroupExpanded(entry.title)) {
                    <div class="nav-group-items">
                      @for (item of entry.items; track item.label) {
                        <a class="nav-link sub-item" [routerLink]="'/ins' + item.route" routerLinkActive="active-link">
                          <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                          <span>{{item.label}}</span>
                        </a>
                      }
                    </div>
                  }
                </div>
              }
            }
          } @else if (activeModule() === 'budget') {
            <a class="nav-link" routerLink="/budget/dashboard" routerLinkActive="active-link">
              <mat-icon class="nav-icon">dashboard</mat-icon>
              <span>Dashboard</span>
            </a>
            @for (group of budgetNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @if (group.subGroups) {
                      @for (sub of group.subGroups; track sub.label) {
                        <div class="nav-sub-group">
                          <button class="nav-sub-group-header" (click)="toggleGroup(group.title + '/' + sub.label)">
                            <mat-icon class="nav-icon">{{sub.icon}}</mat-icon>
                            <span class="nav-sub-group-title">{{sub.label}}</span>
                            <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title + '/' + sub.label)">chevron_right</mat-icon>
                          </button>
                          @if (isGroupExpanded(group.title + '/' + sub.label)) {
                            <div class="nav-sub-group-items">
                              @for (child of sub.children; track child.label) {
                                <a class="nav-link sub-sub-item" [routerLink]="'/budget' + child.route" routerLinkActive="active-link">
                                  <mat-icon class="nav-icon">{{child.icon}}</mat-icon>
                                  <span>{{child.label}}</span>
                                </a>
                              }
                            </div>
                          }
                        </div>
                      }
                    }
                    @if (group.items) {
                      @for (item of group.items; track item.label) {
                        <a class="nav-link sub-item" [routerLink]="'/budget' + item.route" routerLinkActive="active-link">
                          <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                          <span>{{item.label}}</span>
                        </a>
                      }
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'afs') {
            <a class="nav-link" routerLink="/afs/dashboard" routerLinkActive="active-link">
              <mat-icon class="nav-icon">dashboard</mat-icon>
              <span>Dashboard</span>
            </a>
            @for (group of afsNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @for (item of group.items; track item.label) {
                      <a class="nav-link sub-item" [routerLink]="'/afs' + item.route" routerLinkActive="active-link">
                        <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                        <span>{{item.label}}</span>
                      </a>
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'overtime') {
            @for (item of visibleOvertimeNavItems(); track item.label) {
              <a class="nav-link" [routerLink]="item.route" routerLinkActive="active-link">
                <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                <span>{{item.label}}</span>
              </a>
            }
          } @else if (activeModule() === 'leave') {
            @for (group of leaveNavGroups; track group.title) {
              <div class="nav-group">
                <button class="nav-group-header" (click)="toggleGroup(group.title)">
                  <mat-icon class="nav-icon">{{group.icon}}</mat-icon>
                  <span class="nav-group-title">{{group.title}}</span>
                  <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded(group.title)">chevron_right</mat-icon>
                </button>
                @if (isGroupExpanded(group.title)) {
                  <div class="nav-group-items">
                    @for (item of group.items; track item.label) {
                      <a class="nav-link sub-item" [routerLink]="'/leave' + item.route" routerLinkActive="active-link">
                        <mat-icon class="nav-icon">{{item.icon}}</mat-icon>
                        <span>{{item.label}}</span>
                      </a>
                    }
                  </div>
                }
              </div>
            }
          } @else if (activeModule() === 'sharepoint') {
            <a class="nav-link" routerLink="/sharepoint" routerLinkActive="active-link" [routerLinkActiveOptions]="{exact: true}">
              <mat-icon class="nav-icon">home</mat-icon>
              <span>Document Browser</span>
            </a>
            <div style="padding:6px 16px 4px;font-size:10px;font-weight:700;color:#94a3b8;letter-spacing:.5px;text-transform:uppercase">
              Pinned Libraries
            </div>
            <a class="nav-link sub-item" routerLink="/sharepoint/uat-assets" routerLinkActive="active-link">
              <mat-icon class="nav-icon">folder_open</mat-icon>
              <span>UatAssets</span>
            </a>
            <div style="padding:2px 16px 0 44px;font-size:11px;color:#94a3b8">Sebata2</div>
            <a class="nav-link sub-item" routerLink="/sharepoint/uat-overtime" routerLinkActive="active-link">
              <mat-icon class="nav-icon">folder_open</mat-icon>
              <span>UatOvertime</span>
            </a>
            <div style="padding:2px 16px 0 44px;font-size:11px;color:#94a3b8">Sebata2</div>
            @for (p of pinnedLibs.list(); track p.hostname + p.sitePath + p.libraryName) {
              <a class="nav-link sub-item" routerLink="/sharepoint"
                 [queryParams]="{ host: p.hostname, site: p.sitePath, library: p.libraryName, name: p.siteName }">
                <mat-icon class="nav-icon">folder_open</mat-icon>
                <span>{{ p.libraryName }}</span>
              </a>
              <div style="padding:2px 16px 0 44px;font-size:11px;color:#94a3b8">
                {{ p.siteName }} ·
                <a style="cursor:pointer;color:#3f51b5" (click)="pinnedLibs.remove(p)">unpin</a>
              </div>
            }
          } @else if (activeModule() === 'admin') {
            <!-- API Config (collapsible) -->
            <button class="nav-group-header" (click)="toggleGroup('API Config')">
              <mat-icon class="nav-icon">api</mat-icon>
              <span class="nav-group-title">API Config</span>
              <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded('API Config')">chevron_right</mat-icon>
            </button>
            @if (isGroupExpanded('API Config')) {
              <div class="nav-group-items">
                <a class="nav-link sub-item" routerLink="/admin-settings/assets" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">inventory_2</mat-icon><span>Assets</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/scm" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">local_shipping</mat-icon><span>SCM</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/pos" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">point_of_sale</mat-icon><span>POS</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/payroll" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">payments</mat-icon><span>Payroll</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/idp" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">assignment</mat-icon><span>IDP</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/budget" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">account_balance</mat-icon><span>Budget</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/afs" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">summarize</mat-icon><span>AFS</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/insights" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">trending_up</mat-icon><span>Performance</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/overtime" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">more_time</mat-icon><span>Overtime</span>
                </a>
              </div>
            }
            <!-- Settings (collapsible) -->
            <button class="nav-group-header" (click)="toggleGroup('Admin Settings')">
              <mat-icon class="nav-icon">settings</mat-icon>
              <span class="nav-group-title">Settings</span>
              <mat-icon class="nav-chevron" [class.expanded]="isGroupExpanded('Admin Settings')">chevron_right</mat-icon>
            </button>
            @if (isGroupExpanded('Admin Settings')) {
              <div class="nav-group-items">
                <a class="nav-link sub-item" routerLink="/admin-settings/access-management" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">admin_panel_settings</mat-icon><span>Access Management</span>
                </a>
                <a class="nav-link sub-item" routerLink="/admin-settings/user-roles" routerLinkActive="active-link">
                  <mat-icon class="nav-icon">group</mat-icon><span>User & Roles</span>
                </a>
              </div>
            }
          } @else if (activeModule() === 'settings') {
            <a class="nav-link" routerLink="/settings/access-management" routerLinkActive="active-link">
              <mat-icon class="nav-icon">admin_panel_settings</mat-icon>
              @if (!sidenavCollapsed()) { <span>Access Management</span> }
            </a>
            <a class="nav-link" routerLink="/settings/user-roles" routerLinkActive="active-link">
              <mat-icon class="nav-icon">group</mat-icon>
              @if (!sidenavCollapsed()) { <span>User & Roles</span> }
            </a>
          }
        </nav>
        <div style="padding:12px 16px;border-top:1px solid #e8ecf1;font-size:11px;color:#94a3b8">
          @if (!sidenavCollapsed() || activeModule() !== 'assets') {
            @if (activeModule() === 'scm') { v2.0 · MFMA Compliant }
            @else if (activeModule() === 'pos') { v1.0 · Municipal POS }
            @else if (activeModule() === 'payroll') { v1.0 · MFMA Compliant }
            @else if (activeModule() === 'idp') { v1.0 · IDP Workflow }
            @else if (activeModule() === 'insights') { v1.0 · Performance Mgmt }
            @else if (activeModule() === 'budget') { v1.0 · MFMA Budget }
            @else if (activeModule() === 'afs') { v4.0 · GRAP/MFMA AFS }
            @else if (activeModule() === 'overtime') { v1.0 · Overtime Mgmt }
            @else if (activeModule() === 'leave') { v2.0 · Leave Management }
            @else if (activeModule() === 'sharepoint') { Microsoft 365 · SharePoint }
            @else if (activeModule() === 'admin') { System Administration }
            @else if (activeModule() === 'settings') { System Settings }
            @else { v1.0 · GRAP Compliant }
          }
        </div>
      </aside>

      <div class="main-content">
        <header class="app-toolbar">
          <button mat-icon-button (click)="sidenavCollapsed.set(!sidenavCollapsed())">
            <mat-icon>menu</mat-icon>
          </button>
          <div style="display:flex;align-items:center;gap:12px;margin-left:12px">
            <span class="municipality-name">{{ municipalityName() }}</span>
            <span class="period-badge">FY {{activeFinYear()}} · P{{activePeriod()}}</span>
          </div>
          <div style="flex:1"></div>
          @if (activeModule() === 'assets') {
            <button class="db-toggle"
              [class.sqlserver]="dbToggle.activeBackend() === 'sqlserver'"
              [class.hybrid]="dbToggle.activeBackend() === 'hybrid'"
              (click)="dbToggle.cycleBackend()"
              [matTooltip]="dbToggle.activeBackend() === 'postgresql' ? 'Mode: PostgreSQL — click to switch to SQL Server' : dbToggle.activeBackend() === 'sqlserver' ? 'Mode: SQL Server — click to switch to Hybrid' : 'Mode: Hybrid — click to switch to PostgreSQL'">
              <mat-icon style="font-size:16px">storage</mat-icon>
              @if (dbToggle.activeBackend() === 'postgresql') { <span>PostgreSQL</span> }
              @else if (dbToggle.activeBackend() === 'sqlserver') { <span>SQL Server</span> }
              @else { <span>Hybrid</span> }
            </button>
          }
          <span class="audit-badge"><mat-icon style="font-size:14px">verified</mat-icon> Clean Audit</span>
          <button mat-icon-button [matMenuTriggerFor]="userMenu" style="margin-left:8px">
            <div class="user-avatar">{{ userInitials() }}</div>
          </button>
          <mat-menu #userMenu="matMenu">
            <div style="padding:12px 16px;border-bottom:1px solid #e2e8f0">
              <div style="font-weight:600;font-size:14px">{{ authService.user()?.firstName }} {{ authService.user()?.lastName }}</div>
              <div style="font-size:12px;color:#64748b">{{ authService.user()?.role || 'User' }}</div>
            </div>
            <button mat-menu-item><mat-icon>settings</mat-icon>Settings</button>
            <button mat-menu-item (click)="authService.logout()"><mat-icon>logout</mat-icon>Sign Out</button>
          </mat-menu>
        </header>
        <main class="content-area">
          @if (scmPageTitle(); as title) {
            <h1 class="shell-page-title">{{ title }}</h1>
          }
          <router-outlet />
        </main>
      </div>
    </div>
  `,
  styles: [`
    .shell { display: flex; height: 100vh; overflow: hidden; }
    .app-sidenav {
      width: 240px; background: #ffffff; border-right: 1px solid #e8ecf1; display: flex;
      flex-direction: column; flex-shrink: 0; transition: width 0.2s;
    }
    .app-sidenav.collapsed { width: 64px; }
    .sidenav-header { padding: 20px 16px; border-bottom: 1px solid #e8ecf1; }
    .brand { display: flex; align-items: center; gap: 10px; }
    .brand-icon {
      width: 36px; height: 36px; border-radius: 8px; background: linear-gradient(135deg, #c9a84c, #e0c373);
      display: flex; align-items: center; justify-content: center; flex-shrink: 0;
    }
    .brand-icon mat-icon { color: #0f2b46; font-size: 20px; }
    .brand-name { font-size: 17px; font-weight: 700; color: #1e293b; letter-spacing: 1.5px; }
    .brand-module { font-size: 12px; font-weight: 500; color: #64748b; letter-spacing: 0.5px; }
    .module-grid {
      display: grid; grid-template-columns: 1fr 1fr; gap: 6px; margin-top: 14px;
    }
    .module-chip {
      display: flex; align-items: center; gap: 6px; padding: 7px 10px; border: 1px solid #e2e8f0;
      border-radius: 8px; font-size: 12px; font-weight: 500; cursor: pointer;
      transition: all 0.2s; background: #f8fafc; color: #475569;
      white-space: nowrap; min-width: 0;
    }
    .module-chip:hover { background: #eef2ff; border-color: #c7d2fe; color: #3730a3; }
    .module-chip.active {
      background: linear-gradient(135deg, #0f2b46, #1a3a5c); color: #ffffff;
      border-color: #0f2b46; box-shadow: 0 2px 6px rgba(15,43,70,0.25);
    }
    .module-chip.active .chip-icon { color: #c9a84c; }
    .chip-icon { font-size: 16px; width: 16px; height: 16px; color: #94a3b8; }
    .module-chip:last-child:nth-child(odd) { grid-column: 1 / -1; }
    .nav-list { display: flex; flex-direction: column; gap: 2px; }
    .nav-link {
      display: flex; align-items: center; gap: 12px; padding: 10px 16px; color: #334155;
      font-size: 13px; font-weight: 400; border-radius: 6px; transition: all 0.15s;
      border-left: 3px solid transparent; cursor: pointer; text-decoration: none;
    }
    .nav-link:hover { color: #1e293b; background: #f1f5f9; }
    .nav-link.active-link { color: #2563eb; background: #eef6ff; border-left-color: #3b82f6; }
    .nav-link.sub-item { padding-left: 44px; font-size: 12.5px; }
    .nav-icon { font-size: 20px; width: 20px; height: 20px; color: #94a3b8; }
    .nav-link.active-link .nav-icon { color: #2563eb; }
    .nav-group { display: flex; flex-direction: column; }
    .nav-group-header {
      display: flex; align-items: center; gap: 12px; padding: 10px 16px; color: #334155;
      font-size: 13px; font-weight: 500; border-radius: 6px; transition: all 0.15s;
      border: none; background: transparent; cursor: pointer; width: 100%; text-align: left;
    }
    .nav-group-header:hover { color: #1e293b; background: #f1f5f9; }
    .nav-group-title { flex: 1; }
    .nav-chevron {
      font-size: 18px; width: 18px; height: 18px; color: #94a3b8;
      transition: transform 0.2s;
    }
    .nav-chevron.expanded { transform: rotate(90deg); }
    .nav-group-items { display: flex; flex-direction: column; gap: 1px; }
    .nav-sub-group { display: flex; flex-direction: column; }
    .nav-sub-group-header {
      display: flex; align-items: center; gap: 12px; padding: 10px 16px 10px 44px; color: #334155;
      font-size: 13px; font-weight: 500; border-radius: 6px; transition: all 0.15s;
      border: none; background: transparent; cursor: pointer; width: 100%; text-align: left;
    }
    .nav-sub-group-header:hover { color: #1e293b; background: #f1f5f9; }
    .nav-sub-group-title { flex: 1; }
    .nav-sub-group-items { display: flex; flex-direction: column; gap: 1px; }
    .nav-link.sub-sub-item { padding-left: 68px; font-size: 12.5px; }
    .main-content { flex: 1; display: flex; flex-direction: column; overflow: hidden; }
    .app-toolbar {
      background: white; border-bottom: 1px solid #e2e8f0; height: 56px; padding: 0 8px;
      display: flex; align-items: center; flex-shrink: 0;
    }
    .municipality-name { font-size: 14px; font-weight: 600; color: #1e293b; }
    .period-badge {
      display: inline-flex; align-items: center; background: #e8f5e9; color: #2e7d32;
      font-size: 12px; font-weight: 600; padding: 4px 12px; border-radius: 16px;
    }
    .db-toggle {
      display: inline-flex; align-items: center; gap: 6px; background: #e8f5e9; color: #2e7d32;
      font-size: 12px; font-weight: 600; padding: 4px 12px; border-radius: 16px; border: none;
      cursor: pointer; margin-right: 8px; transition: all 0.2s;
    }
    .db-toggle:hover { background: #c8e6c9; }
    .db-toggle.sqlserver { background: #e3f2fd; color: #1565c0; }
    .db-toggle.sqlserver:hover { background: #bbdefb; }
    .db-toggle.hybrid { background: #f3e5f5; color: #6a1b9a; }
    .db-toggle.hybrid:hover { background: #e1bee7; }
    .audit-badge {
      display: inline-flex; align-items: center; gap: 4px; background: #fef3c7; color: #92400e;
      font-size: 11px; font-weight: 600; padding: 4px 10px; border-radius: 12px;
    }
    .user-avatar {
      width: 32px; height: 32px; border-radius: 50%; background: #0f2b46; color: white;
      display: flex; align-items: center; justify-content: center; font-size: 12px; font-weight: 600;
    }
    .content-area { flex: 1; overflow-y: auto; padding: 24px; background: #f8f9fb; }
    @media (max-width: 768px) {
      .municipality-name, .period-badge, .audit-badge { display: none; }
      .app-sidenav:not(.collapsed) { position: absolute; z-index: 100; height: 100%; box-shadow: 4px 0 12px rgba(0,0,0,0.1); }
    }
  `]
})
export class ShellComponent implements OnInit, OnDestroy {
  sidenavCollapsed = signal(false);
  activeModule = signal<AppModule>('home');
  private currentUrl = signal('');

  // Most SCM pages have no heading of their own (the standalone app showed the title in its own toolbar),
  // so the shell shows the active menu item's label. _page-heading.scss hides it on a page that has an h1.
  scmPageTitle = computed(() => {
    const path = this.currentUrl().split(/[?#]/)[0];
    if (!path.startsWith('/scm/')) return '';
    const page = path.slice('/scm'.length);
    const item = this.scmNavGroups
      .flatMap(group => group.items)
      .find(i => i.route !== '/supplier-portal' && (page === i.route || page.startsWith(i.route + '/')));
    return item?.label ?? '';
  });
  private expandedGroups = signal<Set<string>>(new Set(['API Config']));
  private routeSub!: Subscription;

  constructor(
    public authService: AuthService,
    private router: Router,
    public dbToggle: DatabaseToggleService,
    public orgSettings: OrgSettingsService,
    private injector: Injector,
    public pinnedLibs: PinnedLibrariesService,
    private moduleConfigSync: ModuleConfigSyncService,
  ) {}

  ngOnInit() {
    // Apply the SharePoint settings saved on the server (retries while sign-in finishes).
    this.moduleConfigSync.pullWithRetry();
    this.syncModuleFromUrl(this.router.url);
    this.routeSub = this.router.events
      .pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe(e => this.syncModuleFromUrl(e.urlAfterRedirects));
  }

  ngOnDestroy() {
    if (this.routeSub) this.routeSub.unsubscribe();
  }

  userInitials = computed(() => {
    const u = this.authService.user();
    if (!u) return 'U';
    return ((u.firstName?.[0] || '') + (u.lastName?.[0] || '')).toUpperCase() || 'U';
  });

  // POS and SharePoint chips are still in active development, so show them only
  // when running locally (ng serve → isDevMode() === true) and hide them on the
  // deployed production build (ng build → isDevMode() === false). Performance
  // (insights) came off this list on 2026-08-27 - Pass 4 verified it renders real
  // production data end-to-end (dashboard, FIN YEAR, nav matching the live site),
  // so it's no longer dev-only.
  private readonly _isDev = isDevMode();
  showDevModules(): boolean { return this._isDev; }

  // POS is still in active development — hidden on production builds regardless
  // of access grants. (SharePoint was removed from this list so users with the
  // SharePoint grant see it on prod; keep the dashboard's list in sync.)
  private readonly _devOnlyModules = new Set<string>(['pos']);

  /**
   * Whether a module chip should render: the user must have access to the
   * module AND (for in-development modules) be running a dev build. superUsers
   * pass the access check for everything (see AuthService.canAccessModule).
   */
  canShowModule(code: string): boolean {
    if (this._devOnlyModules.has(code) && !this._isDev) return false;
    return this.authService.canAccessModule(code);
  }

  // Municipality name from the Assets settings API (GET /api/settings →
  // municipality_name). OrgSettingsService is root-provided and auto-loads on
  // construction, so the header reflects the configured municipality instead of a
  // hardcoded value. Falls back while settings are still loading / unavailable.
  municipalityName = computed(() => {
    const s = this.orgSettings.settings();
    return (s && s.municipality_name) ? s.municipality_name : 'Loading…';
  });

  activeFinYear = computed(() => {
    const s = this.orgSettings.settings();
    if (s && s.financial_year) return s.financial_year;
    const now = new Date();
    const year = now.getFullYear();
    const month = now.getMonth() + 1;
    if (month >= 7) return year + '/' + (year + 1);
    return (year - 1) + '/' + year;
  });

  activePeriod = computed(() => {
    const s = this.orgSettings.settings();
    if (s && s.current_period_month) return s.current_period_month;
    if (s && s.current_period) return s.current_period;
    const month = new Date().getMonth() + 1;
    return month >= 7 ? month - 6 : month + 6;
  });

  private syncModuleFromUrl(url: string) {
    this.currentUrl.set(url);
    let mod: AppModule = 'home';
    if (url.startsWith('/assets')) mod = 'assets';
    else if (url.startsWith('/scm')) mod = 'scm';
    else if (url.startsWith('/pos')) mod = 'pos';
    else if (url.startsWith('/payroll')) mod = 'payroll';
    else if (url.startsWith('/idp')) mod = 'idp';
    else if (url.startsWith('/ins')) mod = 'insights';
    else if (url.startsWith('/budget')) mod = 'budget';
    else if (url.startsWith('/afs')) mod = 'afs';
    else if (url.startsWith('/overtime')) mod = 'overtime';
    else if (url.startsWith('/leave')) mod = 'leave';
    else if (url.startsWith('/sharepoint')) mod = 'sharepoint'; // covers /sharepoint and /sharepoint/uat-assets
    else if (url.startsWith('/settings')) mod = 'settings'; // covers /settings and /settings/:page
    else if (url.startsWith('/admin-settings')) mod = 'admin'; // covers /admin-settings and /admin-settings/:module
    this.activeModule.set(mod);
  }

  setModule(mod: AppModule) {
    const routeMap: Record<AppModule, string> = {
      home: '/dashboard',
      assets: '/assets/dashboard',
      scm: '/scm/dashboard',
      pos: '/pos',
      payroll: '/payroll/dashboard',
      idp: '/idp/dashboard',
      insights: '/ins',
      budget: '/budget',
      afs: '/afs',
      overtime: '/overtime',
      leave: '/leave',
      sharepoint: '/sharepoint',
      admin: '/admin-settings/assets',
      settings: '/settings/access-management'
    };
    this.router.navigate([routeMap[mod]]);
  }

  toggleGroup(title: string) {
    const current = new Set(this.expandedGroups());
    if (current.has(title)) { current.delete(title); } else { current.add(title); }
    this.expandedGroups.set(current);
  }

  isGroupExpanded(title: string): boolean {
    return this.expandedGroups().has(title);
  }

  assetNavItems: NavItem[] = [
    { label: 'Assets Dashboard', icon: 'dashboard', route: '/assets/dashboard' },
    { label: 'Asset Records', icon: 'inventory_2', route: '/assets/assets' },
    { label: 'Acquisitions', icon: 'add_business', route: '/assets/acquisitions' },
    { label: 'Capital Projects (WIP)', icon: 'construction', route: '/assets/wip' },
    { label: 'Transactions', icon: 'swap_horiz', route: '/assets/transactions' },
    { label: 'Maintenance', icon: 'build', route: '/assets/maintenance/requests' },
    { label: 'Asset Verification', icon: 'fact_check', route: '/assets/verification' },
    { label: 'Workflow Inbox', icon: 'task_alt', route: '/assets/workflows' },
    { label: 'Reports', icon: 'summarize', route: '/assets/reports' },
    { label: 'Reconciliation', icon: 'balance', route: '/assets/reconciliation' },
    { label: 'Configuration', icon: 'settings', route: '/assets/config' },
    { label: 'Bulk Upload', icon: 'cloud_upload', route: '/assets/bulk-upload' },
    { label: 'Administration', icon: 'admin_panel_settings', route: '/assets/admin' },
  ];

  scmNavGroups: NavGroup[] = [
    {
      title: 'Procurement', icon: 'shopping_bag',
      items: [
        { label: 'Demand', icon: 'trending_up', route: '/demand' },
        { label: 'Requisitions', icon: 'description', route: '/requisitions' },
        { label: 'Quotations', icon: 'request_quote', route: '/quotations' },
        { label: 'Informal Tenders', icon: 'format_list_numbered', route: '/informal-tenders' },
        { label: 'Tenders', icon: 'gavel', route: '/tenders' },
        { label: 'Purchase Orders', icon: 'shopping_cart', route: '/orders' }
      ]
    },
    {
      title: 'Receiving & Payments', icon: 'local_shipping',
      items: [
        { label: 'Goods Receipt', icon: 'inventory', route: '/grn' },
        { label: 'Goods Returns', icon: 'assignment_return', route: '/gra' },
        { label: 'Invoices', icon: 'receipt_long', route: '/invoices' },
        { label: 'Payments', icon: 'payment', route: '/payments' },
        { label: 'Interest Charges', icon: 'account_balance', route: '/interest-charges' }
      ]
    },
    {
      title: 'Inventory & Stores', icon: 'warehouse',
      items: [
        { label: 'Inventory', icon: 'inventory_2', route: '/inventory' },
        { label: 'Water Inventory', icon: 'water_drop', route: '/water-inventory' },
        { label: 'Land Inventory', icon: 'terrain', route: '/land-inventory' }
      ]
    },
    {
      title: 'Vendor Management', icon: 'business_center',
      items: [
        { label: 'Vendors', icon: 'business', route: '/suppliers' },
        { label: 'Supplier Performance', icon: 'speed', route: '/supplier-performance' },
        { label: 'Supplier Portal', icon: 'storefront', route: '/supplier-portal' },
        { label: 'Contracts', icon: 'handshake', route: '/contracts' }
      ]
    },
    {
      title: 'Compliance', icon: 'verified_user',
      items: [
        { label: 'IFW Register', icon: 'warning', route: '/ifw-register' },
        { label: 'Audit Trail', icon: 'security', route: '/audit-trail' },
        { label: 'Delegations', icon: 'account_tree', route: '/delegations' }
      ]
    },
    {
      title: 'Reports', icon: 'bar_chart',
      items: [
        { label: 'Reports', icon: 'assessment', route: '/reports' },
        { label: 'Analytics', icon: 'analytics', route: '/analytics' },
        { label: 'BI Dashboards', icon: 'dashboard', route: '/bi-dashboards' },
        { label: 'Financial Integration', icon: 'account_balance_wallet', route: '/financial-integration' }
      ]
    },
    {
      title: 'Settings', icon: 'settings',
      items: [
        { label: 'Users & Roles', icon: 'admin_panel_settings', route: '/admin/users' },
        { label: 'SCM Configuration', icon: 'tune', route: '/admin/system-config' }
      ]
    }
  ];

  posNavGroups: NavGroup[] = [
    {
      title: 'Billing & Payments', icon: 'point_of_sale',
      items: [
        { label: 'POS Receipting', icon: 'point_of_sale', route: '/pos' },
        { label: 'Supervisor', icon: 'supervisor_account', route: '/supervisor' },
        { label: 'Billing Dashboard', icon: 'bar_chart', route: '/billing-dashboard' },
        { label: 'Direct Deposits', icon: 'account_balance', route: '/direct-deposits/manual' },
        { label: 'Auto Allocation', icon: 'auto_fix_high', route: '/direct-deposits/auto' },
        { label: 'Third Party Payments', icon: 'groups', route: '/third-party/processing' },
        { label: 'Bulk Allocation', icon: 'upload_file', route: '/bulk-allocation' }
      ]
    },
    {
      title: 'Enquiries & Receipts', icon: 'search',
      items: [
        { label: 'General Enquiries', icon: 'manage_search', route: '/enquiries/general' },
        { label: 'View Receipts', icon: 'description', route: '/view-receipts' }
      ]
    },
    {
      title: 'Consumer Management', icon: 'person_add',
      items: [
        { label: 'Property Onboarding', icon: 'add_home_work', route: '/consumer/onboarding' },
        { label: 'Entity Management', icon: 'manage_accounts', route: '/consumer/entities' },
        { label: 'Bulk Import', icon: 'upload_file', route: '/consumer/bulk-import' }
      ]
    },
    {
      title: 'Indigent Management', icon: 'volunteer_activism',
      items: [
        { label: 'Dashboard', icon: 'dashboard', route: '/indigent/dashboard' },
        { label: 'Applications', icon: 'assignment', route: '/indigent/application' },
        { label: 'Site Verification', icon: 'fact_check', route: '/indigent/verification' },
        { label: 'Document Verification', icon: 'verified_user', route: '/indigent/doc-verification' },
        { label: 'Authorization', icon: 'verified', route: '/indigent/authorization' },
        { label: 'Indigent Register', icon: 'list_alt', route: '/indigent/register' },
        { label: 'Reapplication', icon: 'refresh', route: '/indigent/reapplication' },
        { label: 'Termination', icon: 'cancel', route: '/indigent/termination' },
        { label: 'Bulk Upload', icon: 'upload_file', route: '/indigent/bulk-upload' },
        { label: 'Configuration', icon: 'settings', route: '/indigent/config' },
        { label: 'Reports', icon: 'assessment', route: '/indigent/reports' }
      ]
    },
    {
      title: 'Communications', icon: 'forum',
      items: [
        { label: 'Client Messaging', icon: 'mail', route: '/communications' },
        { label: 'Post-Billing SMS', icon: 'sms', route: '/communications/post-billing-sms' }
      ]
    },
    {
      title: 'Debt Management', icon: 'gavel',
      items: [
        { label: 'Section 129 Notices', icon: 'warning', route: '/debt/section129' },
        { label: 'Authorization', icon: 'verified', route: '/debt/section129/authorize' },
        { label: 'Configuration', icon: 'settings', route: '/debt/section129/config' },
        { label: 'Handover Management', icon: 'assignment_ind', route: '/debt/handover' },
        { label: 'Handover Authorization', icon: 'verified', route: '/debt/handover/authorize' },
        { label: 'Handover Termination', icon: 'cancel', route: '/debt/handover/terminate' },
        { label: 'Batch Processing', icon: 'batch_prediction', route: '/debt/batch-processing' },
        { label: 'Process Monitoring', icon: 'monitor_heart', route: '/debt/process-monitoring' },
        { label: 'Document Templates', icon: 'article', route: '/debt/document-templates' },
        { label: 'Digital Signatures', icon: 'draw', route: '/debt/digital-signatures' },
        { label: 'Process Engine', icon: 'engineering', route: '/debt/process-engine' }
      ]
    },
    {
      title: 'Reports & Analytics', icon: 'summarize',
      items: [
        { label: 'Section 129 Report', icon: 'summarize', route: '/debt/section129-report' },
        { label: 'Handover Report', icon: 'summarize', route: '/debt/handover-report' },
        { label: 'SMS Log Report', icon: 'sms', route: '/debt/sms-log-report' },
        { label: 'Risk Scoring', icon: 'trending_up', route: '/debt/risk-scoring' },
        { label: 'Qualification Rules', icon: 'rule', route: '/debt/qualification-rules' },
        { label: 'Communication Timeline', icon: 'timeline', route: '/debt/communication-timelines' },
        { label: 'Comms Dashboard', icon: 'dashboard', route: '/debt/communication-dashboard' }
      ]
    },
    {
      title: 'Legal & Compliance', icon: 'balance',
      items: [
        { label: 'Legal Rules', icon: 'gavel', route: '/legal/rules' },
        { label: 'Audit Trail', icon: 'history', route: '/legal/audit-trail' },
        { label: 'Evidence Bundle', icon: 'folder_special', route: '/legal/evidence-bundle' }
      ]
    },
    {
      title: 'Analytics & Insights', icon: 'analytics',
      items: [
        { label: 'Executive Dashboard', icon: 'leaderboard', route: '/analytics/executive-dashboard' },
        { label: 'Predictive Forecasting', icon: 'auto_graph', route: '/analytics/predictive-forecasting' },
        { label: 'Geographic Mapping', icon: 'map', route: '/analytics/geographic-mapping' },
        { label: 'Account Ageing Summary', icon: 'table_chart', route: '/analytics/ageing-summary' }
      ]
    },
    {
      title: 'Administration', icon: 'settings',
      items: [
        { label: 'Settings', icon: 'tune', route: '/settings' }
      ]
    }
  ];

  // Mirrors the standalone Payroll sidebar (client/src/app/layout/sidebar).
  // Dashboard + Employee Self-Service are rendered as top-level links above.
  // Routes are prefixed with /payroll by the template.
  payrollNavGroups: BudgetNavGroup[] = [
    {
      title: 'HR Management', icon: 'people',
      items: [
        { label: 'Job Profiles', icon: 'description', route: '/job-profiles' },
        { label: 'Positions', icon: 'work', route: '/positions' },
        { label: 'Organogram', icon: 'account_tree', route: '/organogram' },
        { label: 'Employees', icon: 'badge', route: '/employees' },
        { label: 'Salary Structure', icon: 'tune', route: '/salary-structure' }
      ]
    },
    {
      title: 'Payroll Management', icon: 'payments',
      items: [
        { label: 'Payslips', icon: 'receipt_long', route: '/payroll/payslip-view' },
        { label: 'Payroll Run', icon: 'play_circle', route: '/payroll/run' }
      ],
      subGroups: [
        {
          label: 'Transactions', icon: 'swap_horiz',
          children: [
            { label: 'Wages', icon: 'monetization_on', route: '/payroll/wages' },
            { label: 'Overtime', icon: 'more_time', route: '/payroll/overtime' },
            { label: 'Installments', icon: 'event_repeat', route: '/payroll/installments' },
            { label: 'Claims', icon: 'request_quote', route: '/payroll/claims' }
          ]
        }
      ]
    },
    {
      title: 'Time Management', icon: 'schedule',
      items: [
        { label: 'Attendance', icon: 'co_present', route: '/time/attendance' }
      ]
    },
    {
      title: 'Leave Management', icon: 'event_note',
      items: [
        { label: 'Leave Requests', icon: 'description', route: '/leave/requests' },
        { label: 'Leave Adjustments', icon: 'tune', route: '/leave/adjustments' },
        { label: 'Leave Calendar', icon: 'calendar_month', route: '/leave/calendar' }
      ]
    },
    {
      title: 'Reports', icon: 'bar_chart',
      items: [
        { label: 'Reports', icon: 'summarize', route: '/reports' }
      ]
    },
    {
      title: 'Configuration', icon: 'settings',
      subGroups: [
        {
          label: 'Company', icon: 'business',
          children: [
            { label: 'Municipality Details', icon: 'location_city', route: '/settings/municipality' },
            { label: 'Constants', icon: 'numbers', route: '/settings/constants' }
          ]
        },
        {
          label: 'HR Structure', icon: 'account_tree',
          children: [
            { label: 'Employee Sub Types', icon: 'category', route: '/settings/employee-types' },
            { label: 'Conditions of Service', icon: 'rule', route: '/settings/conditions' },
            { label: 'Task Grades & Notches', icon: 'grade', route: '/settings/task-grades' },
            { label: 'Upper Limits', icon: 'vertical_align_top', route: '/settings/upper-limits' },
            { label: 'Employment Change Reasons', icon: 'sync_alt', route: '/settings/employment-changes' },
            { label: 'Approval Config', icon: 'approval', route: '/settings/approval-config' }
          ]
        },
        {
          label: 'Payroll Setup', icon: 'tune',
          children: [
            { label: 'Tax Tables', icon: 'table_chart', route: '/settings/tax' },
            { label: 'IRP5 Source Codes', icon: 'code', route: '/settings/irp5-source-codes' },
            { label: 'Payroll Cycles', icon: 'loop', route: '/settings/payroll-cycles' },
            { label: 'Tax Year Setup', icon: 'event', route: '/settings/tax-year-setup' }
          ]
        },
        {
          label: 'Time', icon: 'schedule',
          children: [
            { label: 'Work Shifts', icon: 'work_history', route: '/config/work-shifts' },
            { label: 'Shift Rotations', icon: 'sync', route: '/config/shift-rotations' }
          ]
        },
        {
          label: 'Leave', icon: 'event_note',
          children: [
            { label: 'Leave Configuration', icon: 'rule', route: '/config/leave' },
            { label: 'Public Holidays', icon: 'flag', route: '/config/leave/public-holidays' }
          ]
        },
        {
          label: 'Benefits', icon: 'health_and_safety',
          children: [
            { label: 'Medical Aid Schemes', icon: 'local_hospital', route: '/medical-aid-schemes' },
            { label: 'Retirement Funds', icon: 'savings', route: '/retirement-funds' },
            { label: 'Trade Unions', icon: 'groups', route: '/trade-unions' }
          ]
        },
        {
          label: 'Pay Structure', icon: 'account_balance_wallet',
          children: [
            { label: 'Pay Points', icon: 'point_of_sale', route: '/pay-points' },
            { label: 'Salary Transactions', icon: 'payments', route: '/settings/salary-heads' },
            { label: 'Salary Transaction Groups', icon: 'list_alt', route: '/settings/salary-trans-groups' },
            { label: 'Claim Types', icon: 'category', route: '/settings/claim-configurations' },
            { label: 'GL Integration', icon: 'sync', route: '/settings/gl-integration' }
          ]
        }
      ]
    }
  ];

  idpNavGroups: NavGroup[] = [
    {
      title: 'Planning', icon: 'timeline',
      items: [
        { label: 'Process Plan', icon: 'timeline', route: '/process-plan' },
        { label: 'Strategic Objectives', icon: 'flag', route: '/objectives' },
        { label: 'Projects', icon: 'folder_open', route: '/projects' },
        { label: 'Spatial Report', icon: 'map', route: '/spatial-report' }
      ]
    },
    {
      title: 'Participation', icon: 'forum',
      items: [
        { label: 'Public Participation', icon: 'forum', route: '/comments' }
      ]
    },
    {
      title: 'Prioritisation', icon: 'format_list_numbered',
      items: [
        { label: 'Framework Config', icon: 'tune', route: '/priority-config' },
        { label: 'Project Scoring', icon: 'format_list_numbered', route: '/prioritisation' }
      ]
    },
    {
      title: 'Documents', icon: 'description',
      items: [
        { label: 'Draft IDP', icon: 'description', route: '/draft-idp' },
        { label: 'Final IDP', icon: 'verified', route: '/final-idp' }
      ]
    },
    {
      title: 'Governance', icon: 'approval',
      items: [
        { label: 'Approvals', icon: 'approval', route: '/approvals' },
        { label: 'GoMuni Submission', icon: 'cloud_upload', route: '/gomuni' }
      ]
    }
  ];

  // As of 2026-08-26 (PerformanceSync.md Pass 4), this is a byte-for-byte mirror of
  // perf-app's own real, current sidebar
  // (Insight-Performance-Hub/artifacts/perf-app/src/app/layout/sidebar/sidebar.component.ts's
  // `NAV` array) -- confirmed against BOTH the local standalone source AND the live
  // deployed production site (platinum-performance-ui.azurewebsites.net), which are
  // in agreement. Earlier passes had accumulated a much more elaborate, partly
  // aspirational nav (Individual, Moderation, AI Insights, Integrations, Audit Trail,
  // an "Approve SDBIP" link, a 13-item Configuration submenu, etc.) that never existed
  // in perf-app's real sidebar at all -- those routes/components still exist in
  // libs/ins (harmless, just unlinked), but showing them in nav was itself the bug the
  // user reported ("a lot of things missing" -- really a lot of things *extra* that
  // didn't match the real product). Re-verify against sidebar.component.ts's `NAV`
  // constant directly if this ever needs to change again, not against libs/ins/routes.ts
  // alone -- a route existing there does not mean the real product links to it.
  insightsNav: InsightsNavEntry[] = [
    { kind: 'link', label: 'Dashboard', icon: 'dashboard', route: '/dashboard' },
    { kind: 'group', title: 'SDBIP', icon: 'apartment', items: [
      { label: 'Compile', icon: 'task_alt', route: '/org-planning/scorecards' },
      { label: 'Review', icon: 'find_in_page', route: '/org-planning/review-sdbip' },
    ]},
    { kind: 'group', title: 'Revised SDBIP', icon: 'autorenew', items: [
      { label: 'Compile', icon: 'task_alt', route: '/revised-sdbip/capture' },
      { label: 'Review', icon: 'find_in_page', route: '/revised-sdbip/review' },
    ]},
    { kind: 'group', title: 'Departmental SDBIP', icon: 'groups', items: [
      { label: 'Compile', icon: 'task_alt', route: '/departmental/scorecards' },
      { label: 'Review', icon: 'find_in_page', route: '/departmental/review' },
    ]},
    { kind: 'group', title: 'Quarterly Actuals', icon: 'fact_check', items: [
      { label: 'Capture', icon: 'description', route: '/actuals/submit' },
      { label: 'Manager Review', icon: 'manage_accounts', route: '/actuals/review-line-manager' },
      { label: 'PMS Review', icon: 'manage_accounts', route: '/actuals/review-pms-manager' },
      { label: 'Internal Audit', icon: 'verified', route: '/actuals/review-internal-audit' },
    ]},
    { kind: 'group', title: 'Mid-Year', icon: 'event_note', items: [
      { label: 'Capture', icon: 'description', route: '/mid-year/capture' },
      { label: 'Manager Review', icon: 'manage_accounts', route: '/mid-year/manager-review' },
      { label: 'PMS Review', icon: 'manage_accounts', route: '/mid-year/pms-review' },
      { label: 'Internal Audit', icon: 'verified', route: '/mid-year/internal-audit' },
    ]},
    { kind: 'group', title: 'Annual', icon: 'calendar_month', items: [
      { label: 'Capture', icon: 'description', route: '/annual/capture' },
      { label: 'Manager Review', icon: 'manage_accounts', route: '/annual/manager-review' },
      { label: 'PMS Review', icon: 'manage_accounts', route: '/annual/pms-review' },
      { label: 'Internal Audit', icon: 'verified', route: '/annual/internal-audit' },
    ]},
    { kind: 'link', label: 'Reports', icon: 'menu_book', route: '/reports/centre' },
    { kind: 'link', label: 'Bulk Upload', icon: 'upload_file', route: '/bulk-upload' },
    { kind: 'link', label: 'Departments', icon: 'domain', route: '/admin/departments' },
    { kind: 'link', label: 'Employees', icon: 'group', route: '/admin/users' },
    { kind: 'link', label: 'Configuration', icon: 'settings', route: '/config' },
  ];

  budgetNavGroups: BudgetNavGroup[] = [
    {
      title: 'Budget Management', icon: 'settings',
      subGroups: [
        {
          label: 'Projects', icon: 'folder_open',
          children: [
            { label: 'Project Budgets', icon: 'table_chart', route: '/projects' },
            { label: 'Project Budgets Grid', icon: 'grid_on', route: '/projects/grid' },
            { label: 'Export Original Budget', icon: 'download', route: '/projects/export-original-budget' },
            { label: 'Export Adjustment Budget', icon: 'download', route: '/projects/export-adjustment-budget' },
            { label: 'Import Projects', icon: 'upload', route: '/projects/import' },
            { label: 'Register Projects / Exception List', icon: 'app_registration', route: '/projects/register' },
            { label: 'Add Zero Budget Items to Current Budget', icon: 'add_circle_outline', route: '/projects/zero-budget' }
          ]
        },
        {
          label: 'Budget Approval', icon: 'approval',
          children: [
            { label: 'Approve Draft', icon: 'rate_review', route: '/budget-approval/approve-draft' },
            { label: 'Approve Final', icon: 'verified', route: '/budget-approval/approve-final' }
          ]
        },
        {
          label: 'Virements', icon: 'swap_horiz',
          children: [
            { label: 'Virement Approval Levels', icon: 'layers', route: '/virement-approval-levels' },
            { label: 'Virement Policy', icon: 'policy', route: '/virement-policy' },
            { label: 'Virements', icon: 'swap_horiz', route: '/virements' },
            { label: 'Virement Approvals', icon: 'task_alt', route: '/virement-approvals' }
          ]
        },
        {
          label: 'Adjustments', icon: 'tune',
          children: [
            { label: 'Request Adjustment', icon: 'request_page', route: '/adjustments/request' },
            { label: 'Approve Adjustment Budget', icon: 'task_alt', route: '/adjustments/approve' }
          ]
        },
        {
          label: 'mSCOA Strings', icon: 'code',
          children: [
            { label: 'Tabled Budget', icon: 'table_chart', route: '/budget-strings/tabled-budget' },
            { label: 'Original Budget', icon: 'description', route: '/budget-strings/original-budget' },
            { label: 'Tabled IDP (PRTA)', icon: 'account_tree', route: '/budget-strings/tabled-idp' },
            { label: 'Original IDP (PROR)', icon: 'account_tree', route: '/budget-strings/original-idp' },
            { label: 'Adjustment Budget', icon: 'tune', route: '/budget-strings/adjustment-budget' },
            { label: 'Adjustment IDP (PRAD)', icon: 'tune', route: '/budget-strings/adjustment-idp' },
            { label: 'Virement', icon: 'swap_horiz', route: '/budget-strings/virement' }
          ]
        }
      ],
      items: [
        { label: 'Budget Versions', icon: 'history', route: '/budget-versions' }
      ]
    },
    {
      title: 'Billing Budgeting', icon: 'receipt_long',
      items: [
        { label: 'Service & Tariffs', icon: 'receipt_long', route: '/billing/tariffs' },
        { label: 'Tariff Scenarios', icon: 'compare_arrows', route: '/billing/scenarios' },
        { label: 'Consumer Data', icon: 'people', route: '/billing/consumers' },
        { label: 'Revenue Projections', icon: 'trending_up', route: '/billing/revenue' },
        { label: 'Property Rates (GRAP 23)', icon: 'home_work', route: '/billing/property-rates' },
        { label: 'Rebates', icon: 'discount', route: '/billing/rebates' },
        { label: 'Draft Revenue Budget', icon: 'summarize', route: '/billing/draft-budget' }
      ]
    },
    {
      title: 'Creditors Budgeting', icon: 'account_balance_wallet',
      items: [
        { label: 'Expenditure & Cost Items', icon: 'category', route: '/creditors/expenditure' },
        { label: 'Expenditure Scenarios', icon: 'compare_arrows', route: '/creditors/scenarios' },
        { label: 'Creditor Categories', icon: 'account_balance', route: '/creditors/categories' },
        { label: 'Expenditure Projections', icon: 'analytics', route: '/creditors/projections' },
        { label: 'Creditor Liabilities', icon: 'account_balance_wallet', route: '/creditors/liabilities' },
        { label: 'Draft Expenditure Budget', icon: 'summarize', route: '/creditors/draft-budget' }
      ]
    },
    {
      title: 'HR & Payroll Budgeting', icon: 'people',
      items: [
        { label: 'Post Establishment', icon: 'badge', route: '/hr-payroll/post-establishment' },
        { label: 'Salary & Benefits', icon: 'calculate', route: '/hr-payroll/salary-calculations' },
        { label: 'Variable Benefits & Travel', icon: 'schedule', route: '/hr-payroll/variable-benefits' },
        { label: 'Statutory Deductions', icon: 'gavel', route: '/hr-payroll/statutory-deductions' },
        { label: 'Benefit Obligations', icon: 'account_balance', route: '/hr-payroll/benefit-obligations' },
        { label: 'Draft Payroll Budget', icon: 'summarize', route: '/hr-payroll/draft-budget' }
      ]
    },
    {
      title: 'Monitoring', icon: 'monitoring',
      items: [
        { label: 'Validation', icon: 'verified', route: '/validation' },
        { label: 'Reports', icon: 'description', route: '/reports' },
        { label: 'Analytics', icon: 'insights', route: '/analytics' }
      ]
    }
  ];

  overtimeNavItems: NavItem[] = [
    { label: 'Dashboard', icon: 'dashboard', route: '/overtime/dashboard' },
    { label: 'Overtime Capture', icon: 'edit_note', route: '/overtime/capture', flag: 'canAccessCapture' },
    { label: 'Overtime Enquiry', icon: 'search', route: '/overtime/enquiry', flag: 'canAccessEnquiry' },
    { label: 'Payroll Processing', icon: 'payments', route: '/overtime/payroll-processing', flag: 'canAccessPayroll' },
    { label: 'Overtime Setup', icon: 'settings', route: '/overtime/setup', flag: 'canAccessConfig' },
  ];

  /**
   * Overtime nav items filtered by the signed-in user's MeDto access flags — mirrors the access
   * control enforced server-side by libs/overtime's permission.guard.ts (same flag names), so an
   * item a user can't open is hidden instead of just being blocked on click.
   *
   * UserContextService is resolved lazily (via Injector, not a constructor param) so its
   * constructor-triggered GET /overtime-app/api/auth/me only fires once the user actually opens
   * the Overtime module — not on every app load regardless of module. Angular memoizes the
   * root-provided singleton, so repeated calls are cheap and return the same instance/signal.
   *
   * While access is still resolving (me() === null), items are shown (fail open) to avoid a
   * flash of "Dashboard only" — the underlying route guard still blocks/redirects if a user
   * clicks through before resolution completes, so this is a display nicety, not the security
   * boundary.
   */
  visibleOvertimeNavItems = computed(() => {
    const userCtx = this.injector.get(UserContextService, null, { optional: true });
    const me = userCtx?.me() ?? null;
    return this.overtimeNavItems.filter(item => !item.flag || me === null || !!me[item.flag]);
  });

  leaveNavGroups: NavGroup[] = [
    {
      title: 'Work Hub', icon: 'grid_view',
      items: [
        { label: 'Dashboard', icon: 'dashboard', route: '/dashboard' },
        { label: 'My Approvals', icon: 'fact_check', route: '/leave-management/approvals' },
      ]
    },
    {
      title: 'Self-Service', icon: 'person',
      items: [
        { label: 'Request Leave', icon: 'edit_note', route: '/leave-management/my-leave' },
        { label: 'My Calendar', icon: 'today', route: '/leave-management/my-calendar' },
      ]
    },
    {
      title: 'Leave Management', icon: 'event_note',
      items: [
        { label: 'Capture Leave (HR)', icon: 'edit_note', route: '/leave-management/capture' },
        { label: 'Leave Calendar', icon: 'calendar_month', route: '/leave-management/calendar' },
        { label: 'Leave Adjustments', icon: 'tune', route: '/leave-management/adjustments' },
        { label: 'Bulk Upload', icon: 'upload_file', route: '/leave-management/bulk-upload' },
      ]
    },
    {
      title: 'Processing', icon: 'event_repeat',
      items: [
        { label: 'Accrual Runs', icon: 'event_repeat', route: '/leave-management/accrual-runs' },
        { label: 'Employee Leave Schemes', icon: 'assignment_ind', route: '/leave-management/employee-schemes' },
        { label: 'Scheme Changes', icon: 'swap_horiz', route: '/leave-management/scheme-changes' },
      ]
    },
    {
      title: 'Reports', icon: 'bar_chart',
      items: [
        { label: 'Leave Register', icon: 'list_alt', route: '/reports/leave-register' },
        { label: 'Leave Balance', icon: 'account_balance', route: '/reports/leave-balance' },
        { label: 'Leave Taken', icon: 'event_available', route: '/reports/leave-taken' },
        { label: 'Leave Taken on a Monday', icon: 'event_note', route: '/reports/leave-taken-on-monday' },
        { label: 'Captured Leave Transactions', icon: 'receipt_long', route: '/reports/captured-transactions' },
        { label: 'Leave Transaction Status', icon: 'pending_actions', route: '/reports/transaction-status' },
      ]
    },
    {
      title: 'Configuration', icon: 'settings',
      items: [
        { label: 'Leave', icon: 'settings', route: '/configuration/leave' },
        { label: 'Leave Approvals', icon: 'approval', route: '/configuration/approvals' },
      ]
    },
    {
      title: 'System', icon: 'monitor_heart',
      items: [
        { label: 'System Status', icon: 'monitor_heart', route: '/system/status' },
      ]
    },
  ];

  afsNavGroups: NavGroup[] = [
    {
      title: 'AFS Builder', icon: 'description',
      items: [
        { label: 'General Information', icon: 'info', route: '/general-information' },
        { label: 'Accounting Policies', icon: 'policy', route: '/accounting-policies' },
        { label: 'Compilations', icon: 'calculate', route: '/compilations' },
        { label: 'Data Sources (TB)', icon: 'table_chart', route: '/tb-import-workbench' },
        { label: 'Opening Balance Control', icon: 'balance', route: '/opening-balance-control' },
        { label: 'Mapping Workbench', icon: 'map', route: '/mapping-workbench' },
        { label: 'Integrity Checks', icon: 'fact_check', route: '/integrity' },
        { label: 'Adjustments', icon: 'tune', route: '/adjustments' },
        { label: 'Versioning & Locking', icon: 'lock', route: '/afs-versions' },
        { label: 'Export Center', icon: 'download', route: '/exports' }
      ]
    },
    {
      title: 'Reference Data', icon: 'library_books',
      items: [
        { label: 'Template Library', icon: 'library_books', route: '/templates' },
        { label: 'Mapping Studio', icon: 'account_tree', route: '/mappings' },
        { label: 'mSCOA Chart', icon: 'schema', route: '/mscoa' },
        { label: 'Reports & Analytics', icon: 'analytics', route: '/reports' }
      ]
    },
    {
      title: 'Audit Collaboration', icon: 'verified_user',
      items: [
        { label: 'Working Papers', icon: 'description', route: '/working-papers' },
        { label: 'RFI Management', icon: 'question_answer', route: '/rfis' },
        { label: 'Audit Findings', icon: 'report_problem', route: '/findings' },
        { label: 'Document Management', icon: 'folder_special', route: '/documents' }
      ]
    },
    {
      title: 'System', icon: 'settings',
      items: [
        { label: 'Administration', icon: 'admin_panel_settings', route: '/admin' },
        { label: 'Rules Engine', icon: 'rule', route: '/admin/validation-rules' }
      ]
    }
  ];
}
