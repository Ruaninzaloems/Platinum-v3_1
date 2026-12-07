import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { PermissionMatrix, RoleGrantsChange, RoleMember, RolePermissionChange } from './leave-permissions.models';

import { environment } from '../../../environment';
@Injectable({ providedIn: 'root' })
export class LeavePermissionsService {
  private readonly http = inject(HttpClient);

  get(): Observable<PermissionMatrix> {
    return this.http.get<PermissionMatrix>(`${environment.apiPrefix}/leave/permissions`);
  }

  /** Saves several roles at once, all or nothing. */
  save(roles: RoleGrantsChange[]): Observable<PermissionMatrix> {
    return this.http.put<PermissionMatrix>(`${environment.apiPrefix}/leave/permissions`, { roles });
  }

  members(roleId: number): Observable<RoleMember[]> {
    return this.http.get<RoleMember[]>(`${environment.apiPrefix}/leave/permissions/roles/${roleId}/users`);
  }

  history(roleId?: number): Observable<RolePermissionChange[]> {
    const params = roleId ? new HttpParams().set('roleId', roleId) : undefined;
    return this.http.get<RolePermissionChange[]>(`${environment.apiPrefix}/leave/permissions/history`, { params });
  }
}
