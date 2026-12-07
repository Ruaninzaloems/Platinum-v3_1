import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';

import { LeaveAuthService } from '../../../core/leave-auth.service';
import { ErrorPopup } from '../../../shared/error-popup';
import {
  LeavePermission,
  PermissionMatrix,
  RoleGrants,
  RoleMember,
  RolePermissionChange,
  permissionLabel,
} from './leave-permissions.models';
import { LeavePermissionsService } from './leave-permissions.service';

type RoleFilter = 'all' | 'granted' | 'changed';

/**
 * Configuration › Leave › Permissions (3312): tick which EMS roles hold each Platinum Leave permission. Only shown
 * while Leave Setup allows permission maintenance. Roles and their users are maintained in EMS.
 */
@Component({
  selector: 'app-leave-permissions',
  imports: [DatePipe, ErrorPopup, MatIconModule, MatProgressSpinnerModule],
  templateUrl: './leave-permissions.html',
  styleUrl: './leave-permissions.scss',
})
export class LeavePermissionsPage {
  private readonly service = inject(LeavePermissionsService);
  private readonly auth = inject(LeaveAuthService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly label = permissionLabel;

  protected readonly matrix = signal<PermissionMatrix | null>(null);
  protected readonly loading = signal(true);
  protected readonly loadFailed = signal(false);
  protected readonly saving = signal(false);
  protected readonly saveError = signal<string | null>(null);
  protected readonly conflict = signal(false);

  protected readonly view = signal<'roles' | 'history'>('roles');
  protected readonly search = signal('');
  protected readonly filter = signal<RoleFilter>('all');
  protected readonly showDisabled = signal(false);

  /** Edited roles only: roleId → the permissions it will hold. */
  protected readonly draft = signal<ReadonlyMap<number, ReadonlySet<number>>>(new Map());

  protected readonly expandedRole = signal<number | null>(null);
  protected readonly members = signal<RoleMember[] | null>(null);
  protected readonly membersFailed = signal(false);

  protected readonly history = signal<RolePermissionChange[] | null>(null);
  protected readonly historyFailed = signal(false);

  protected readonly permissions = computed(() => this.matrix()?.permissions ?? []);

  protected readonly changedRoles = computed(() => {
    const roles = this.matrix()?.roles ?? [];
    return roles.filter((role) => {
      const draft = this.draft().get(role.roleId);
      return draft !== undefined && !sameSet(draft, role.granted);
    });
  });

  protected readonly filtered = computed(() => {
    const text = this.search().trim().toLowerCase();
    const changed = new Set(this.changedRoles().map((role) => role.roleId));
    return (this.matrix()?.roles ?? []).filter((role) => {
      if (!this.showDisabled() && !role.enabled && role.granted.length === 0) {
        return false;
      }
      if (text && !role.description.toLowerCase().includes(text) && String(role.roleId) !== text) {
        return false;
      }
      switch (this.filter()) {
        case 'granted':
          return this.grantedFor(role).size > 0;
        case 'changed':
          return changed.has(role.roleId);
        default:
          return true;
      }
    });
  });

  /** Holders of each permission after the pending changes, for the column footers. */
  protected readonly holders = computed(() => {
    const counts = new Map<number, number>();
    for (const role of this.matrix()?.roles ?? []) {
      for (const id of this.grantedFor(role)) {
        counts.set(id, (counts.get(id) ?? 0) + 1);
      }
    }
    return counts;
  });

  constructor() {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    this.service.get().subscribe({
      next: (matrix) => {
        this.showSaved(matrix);
        this.loading.set(false);
      },
      error: () => {
        this.loadFailed.set(true);
        this.loading.set(false);
      },
    });
  }

  protected grantedFor(role: RoleGrants): ReadonlySet<number> {
    return this.draft().get(role.roleId) ?? new Set(role.granted);
  }

  protected isGranted(role: RoleGrants, permission: LeavePermission): boolean {
    return this.grantedFor(role).has(permission.id);
  }

  protected isChanged(role: RoleGrants, permission: LeavePermission): boolean {
    return this.isGranted(role, permission) !== role.granted.includes(permission.id);
  }

  /** New grants need an enabled role and an enabled permission; an existing grant can always be removed. */
  protected canToggle(role: RoleGrants, permission: LeavePermission): boolean {
    return this.isGranted(role, permission) || (role.enabled && permission.enabled);
  }

  protected toggle(role: RoleGrants, permission: LeavePermission): void {
    if (this.saving() || !this.canToggle(role, permission)) {
      return;
    }
    const next = new Set(this.grantedFor(role));
    if (next.has(permission.id)) {
      next.delete(permission.id);
    } else {
      next.add(permission.id);
    }
    this.setDraft(role, next);
  }

  /** Ticks every permission of the role, or clears them all when every one is already ticked. */
  protected toggleRow(role: RoleGrants): void {
    if (this.saving()) {
      return;
    }
    const grantable = this.permissions().filter((permission) => this.canToggle(role, permission));
    const all = grantable.every((permission) => this.isGranted(role, permission));
    const next = new Set(this.grantedFor(role));
    for (const permission of grantable) {
      if (all) {
        next.delete(permission.id);
      } else if (role.enabled && permission.enabled) {
        next.add(permission.id);
      }
    }
    this.setDraft(role, next);
  }

  protected discard(): void {
    this.draft.set(new Map());
    this.saveError.set(null);
    this.conflict.set(false);
  }

  protected save(): void {
    const changed = this.changedRoles();
    if (changed.length === 0 || this.saving()) {
      return;
    }
    this.saving.set(true);
    this.saveError.set(null);
    this.conflict.set(false);
    this.service
      .save(
        changed.map((role) => ({
          roleId: role.roleId,
          expected: [...role.granted],
          granted: [...this.grantedFor(role)].sort((a, b) => a - b),
        })),
      )
      .subscribe({
        next: (matrix) => {
          this.saving.set(false);
          this.showSaved(matrix);
          this.history.set(null);
          this.snackBar.open(
            `Leave permissions saved for ${changed.length} role${changed.length === 1 ? '' : 's'}.`,
            'Close',
            { duration: 4000 },
          );
          // The signed-in user's own roles may have changed.
          this.auth.refresh().subscribe({ error: () => undefined });
        },
        error: (error: HttpErrorResponse) => {
          this.saving.set(false);
          this.conflict.set(error.status === 409);
          this.saveError.set(errorMessage(error));
        },
      });
  }

  protected toggleMembers(role: RoleGrants): void {
    if (this.expandedRole() === role.roleId) {
      this.expandedRole.set(null);
      return;
    }
    this.expandedRole.set(role.roleId);
    this.members.set(null);
    this.membersFailed.set(false);
    this.service.members(role.roleId).subscribe({
      next: (members) => {
        if (this.expandedRole() === role.roleId) {
          this.members.set(members);
        }
      },
      error: () => {
        if (this.expandedRole() === role.roleId) {
          this.membersFailed.set(true);
        }
      },
    });
  }

  protected showView(view: 'roles' | 'history'): void {
    this.view.set(view);
    if (view === 'history' && this.history() === null) {
      this.historyFailed.set(false);
      this.service.history().subscribe({
        next: (history) => this.history.set(history),
        error: () => this.historyFailed.set(true),
      });
    }
  }

  protected permissionName(id: number): string {
    const permission = this.permissions().find((p) => p.id === id);
    return permission ? permissionLabel(permission) : String(id);
  }

  protected onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  protected onFilter(event: Event): void {
    this.filter.set((event.target as HTMLSelectElement).value as RoleFilter);
  }

  protected onShowDisabled(event: Event): void {
    this.showDisabled.set((event.target as HTMLInputElement).checked);
  }

  private setDraft(role: RoleGrants, granted: Set<number>): void {
    const draft = new Map(this.draft());
    if (sameSet(granted, role.granted)) {
      draft.delete(role.roleId);
    } else {
      draft.set(role.roleId, granted);
    }
    this.draft.set(draft);
  }

  private showSaved(matrix: PermissionMatrix): void {
    this.matrix.set(matrix);
    this.draft.set(new Map());
  }
}

function sameSet(a: ReadonlySet<number>, b: readonly number[]): boolean {
  return a.size === b.length && b.every((id) => a.has(id));
}

function errorMessage(error: HttpErrorResponse): string {
  const body = error.error as { title?: string; errors?: Record<string, string[]> } | null;
  if (error.status === 400 && body?.errors) {
    return Object.values(body.errors).flat().join(' ');
  }
  if ((error.status === 409 || error.status === 403 || error.status === 404) && body?.title) {
    return body.title;
  }
  return 'The Leave permissions could not be saved. Please try again.';
}
