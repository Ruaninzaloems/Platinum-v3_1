import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, map, of, tap } from 'rxjs';

import { environment } from '../environment';

/** The signed-in user; userId is User_UserDetail.User_ID. */
export interface LeaveSessionUser {
  userId: number;
  userName: string;
  firstName: string;
  lastName: string;
  displayName: string;
  isSuperUser?: boolean;
}

interface SessionResponse {
  authenticated: boolean;
  user: LeaveSessionUser | null;
  permissions: number[];
  database?: string | null;
  version?: string | null;
}

/**
 * Monorepo replacement for the standalone's cookie-based AuthService.
 *
 * In the monorepo the user is already authenticated through the shell (POS login).
 * The shell's global JWT is forwarded to the Leave API via the /leave-app proxy,
 * and the Leave API's additive JWT bearer scheme (monorepo-only adaptation) validates
 * it and builds the same ClaimsPrincipal the cookie login would. This service calls
 * GET /leave-app/api/auth/session to retrieve the user profile and Leave permissions.
 *
 * Login/logout are not needed here (the shell owns them).
 */
@Injectable({ providedIn: 'root' })
export class LeaveAuthService {
  private readonly http = inject(HttpClient);
  private loaded = false;

  readonly user = signal<LeaveSessionUser | null>(null);
  readonly isAuthenticated = computed(() => this.user() !== null);
  readonly permissions = signal<ReadonlySet<number>>(new Set());
  readonly database = signal<string | null>(null);
  readonly apiVersion = signal<string | null>(null);

  has(permission: number): boolean {
    return this.permissions().has(permission);
  }

  refresh(): Observable<LeaveSessionUser | null> {
    return this.http.get<SessionResponse>(`${environment.apiPrefix}/auth/session`).pipe(
      tap((session) => {
        this.database.set(session.database ?? null);
        this.apiVersion.set(session.version ?? null);
        this.apply(session.authenticated ? session : null);
      }),
      map((session) => (session.authenticated ? session.user : null)),
    );
  }

  ensureLoaded(): Observable<LeaveSessionUser | null> {
    return this.loaded ? of(this.user()) : this.refresh();
  }

  /** Not used in the monorepo (the shell owns login/logout), but kept for interface compatibility. */
  sessionEnded(): void {
    this.apply(null);
  }

  private apply(session: SessionResponse | null): void {
    this.user.set(session?.user ?? null);
    this.permissions.set(new Set(session?.permissions ?? []));
    this.loaded = true;
  }
}
