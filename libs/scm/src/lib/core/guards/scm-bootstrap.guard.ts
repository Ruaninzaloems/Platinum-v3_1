import { inject } from '@angular/core';
import { CanActivateFn } from '@angular/router';
import { AuthService } from '../services/auth.service';

let bootstrapInFlight: Promise<boolean> | null = null;

// MONOREPO-ONLY: a token saved by an earlier visit may have expired, or SCM-API may no longer accept
// it ("Authentication required" on every page). So fetch a new one once per app load, and on expiry.
let renewedThisLoad = false;

function isUnexpired(token: string | null): boolean {
  if (!token) return false;
  try {
    const payload = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const { exp } = JSON.parse(atob(payload));
    return !exp || exp * 1000 > Date.now() + 60_000;
  } catch {
    return false;
  }
}

export const scmBootstrapGuard: CanActivateFn = () => {
  const authService = inject(AuthService);

  if (renewedThisLoad && isUnexpired(localStorage.getItem('scm_token'))) return true;

  bootstrapInFlight ??= new Promise<boolean>((resolve) => {
    // If SCM-API cannot be reached, open the page anyway: it reports its own error and the
    // next navigation tries again.
    const done = (renewed: boolean) => {
      renewedThisLoad = renewed;
      bootstrapInFlight = null;
      resolve(true);
    };
    authService.login('admin', 'admin123').subscribe({
      next: () => done(true),
      error: () => done(false),
    });
  });
  return bootstrapInFlight;
};
