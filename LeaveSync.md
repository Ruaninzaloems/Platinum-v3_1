# LeaveSync -- Standalone -> Monorepo Sync Playbook (Leave module)

Process + prompt for pulling frontend/backend updates from the Leave module's
standalone repo into `Platinum-v3_1`. Modelled on `OvertimeSync.md`.

**Standalone source:** `C:\Repos\Platinum-Leave-Module` (branch `v3`, remote `origin/v3`)
**Monorepo frontend:** `libs/leave/src/lib`
**Monorepo backend:** `LEAVE-API`

---

## Known structure (verified 2026-12-07)

| | Standalone | Monorepo |
|---|---|---|
| Frontend source | `src/platinum-leave-client/src/app` | `libs/leave/src/lib` |
| Backend source | `src/Platinum.Leave.Api`, `.Application`, `.Domain`, `.Infrastructure` | `LEAVE-API/Platinum.Leave.Api`, `.Application`, `.Domain`, `.Infrastructure` |
| API base config | Bare `/api/...` URLs | `environment.apiPrefix: '/leave-app/api'` (services prepend it) |
| Auth stack | **Has its own** -- cookie session `PlatinumLeave.Session`, XSRF tokens, `AuthService`, `auth.guards.ts`, `auth.interceptor.ts`, login page, `layout/shell` | **None of the above.** Rides on the shell's shared auth. Backend identity from POS-API's global JWT via additive JWT bearer scheme (see Auth adaptation below). Frontend uses `LeaveAuthService` (calls `GET /leave-app/api/auth/session` with the JWT). Login/logout owned by the shell. |
| Permission source | Standalone: `permissions.ts` with `AuthService.has(permissionId)` | Monorepo: same `permissions.ts` with `LeaveAuthService.has(permissionId)` -- same Sys_Permission IDs (3300-3316) |
| DB provider | SQL Server only, no EF migrations, manual scripts `docs/database/00-27` | Same (SQL Server, manual scripts, no EF migrations) |
| Connection string | `ConnectionStrings:Platinum` in `appsettings.Development.json` | Same key, masked credentials, points at shared `EMS_GeorgeUAT` |
| Dev port | 5151 | Same (Kestrel endpoint in appsettings.Development.json) |

---

## Adaptation checklist

### Files skipped (standalone-only, not in monorepo)

- `src/platinum-leave-client/src/app/features/login/` -- standalone login page
- `src/platinum-leave-client/src/app/core/auth/auth.service.ts` -- standalone cookie AuthService
- `src/platinum-leave-client/src/app/core/auth/auth.guards.ts` -- standalone auth/guest guards
- `src/platinum-leave-client/src/app/core/auth/auth.interceptor.ts` -- standalone session expiry interceptor
- `src/platinum-leave-client/src/app/layout/shell/` -- standalone shell layout
- `src/platinum-leave-client/src/app/app.config.ts`, `app.ts`, `app.routes.ts` -- standalone bootstrap

### Files created (monorepo-only)

- `libs/leave/src/lib/environment.ts` -- `{ production: false, apiPrefix: '/leave-app/api' }`
- `libs/leave/src/lib/core/leave-auth.service.ts` -- replaces standalone AuthService; calls `/leave-app/api/auth/session`
- `libs/leave/src/lib/core/auth/permissions.ts` -- Permission enum kept, guards adapted to use LeaveAuthService
- `libs/leave/src/lib/routes.ts` -- `LEAVE_ROUTES` (flat children, no login/shell wrappers)
- `libs/leave/src/index.ts` -- exports `LEAVE_ROUTES`, `LeaveAuthService`, `LeavePermission`

### Files adapted in every copied frontend file

- `import { AuthService } from '...core/auth/auth.service'` -> `import { LeaveAuthService } from '...core/leave-auth.service'`
- Bare `'/api/...'` URLs -> `` `${environment.apiPrefix}/...` ``
- `.spec.ts` files NOT adapted (test expectations still use bare `/api/`; they would need matching)

### Backend adaptations (LEAVE-API/)

- `Platinum.Leave.Api/Auth/AuthenticationSetup.cs` -- **MONOREPO-ONLY: additive JWT bearer scheme** (PLATINUM_JWT_SECRET, issuer PlatinumPOS, audience Platinum-Suite). OnTokenValidated resolves the JWT's `name` claim (the username) via IUserCredentialStore and rebuilds the ClaimsPrincipal, and **rejects the token** (`context.Fail`) when there is no name or no matching local user. `sub` is never used: it is the issuing database's user ID. XSRF antiforgery bypassed for JWT requests. Cookie scheme kept registered but unused by the shell.
- `Platinum.Leave.Api/Platinum.Leave.Api.csproj` -- added `Microsoft.AspNetCore.Authentication.JwtBearer` package; removed `PublishClientApp` target (shell serves the SPA in monorepo).
- `Directory.Packages.props` -- added JwtBearer version 10.0.12.
- `appsettings.Development.json` -- added `ConnectionStrings:Platinum` (masked), `Kestrel` port 5151, `ApprovalProcessing/AccrualProcessing/Notifications` OFF.

### Shell touch points

- `tsconfig.base.json` -- `@platinumv3/leave` path alias
- `apps/shell/src/app/app.routes.ts` -- lazy route `/leave` + `leave-app` redirects
- `apps/shell/proxy.conf.json` -- `/leave-app/api` -> `https://platinum-v3-leave-api.azurewebsites.net` (owner decision 2026-12-07; do not revert to localhost or the standalone dev API). A LOCAL shell can only sign in there if local POS-API signs with the same PLATINUM_JWT_SECRET as the Azure app.
- `libs/shared/auth/src/lib/auth.interceptor.ts` -- `/leave-app/api/` in `GLOBAL_JWT_PREFIXES` (without it NO token is sent) and excluded from the 401 sign-out. Do not remove.
- `azure-pipelines.yml` -- `Leave_API` job deploys `LEAVE-API` to `Platinum-V3-Leave-API` (App Service on plan AI-Service-Linux-API, created 2026-12-07). No MBM job.
- `apps/shell/server.js` -- `LEAVE_API_URL` env var + `mountProxy('/leave-app/api', ...)`
- `apps/shell/src/app/layout/shell.component.ts` -- `'leave'` in AppModule type, module chip, brand label, nav groups (7 groups mirroring standalone sidebar), URL sync, route map, footer version

---

## Do-not-revert items (monorepo-only adaptations)

1. **JWT bearer scheme in AuthenticationSetup.cs** -- the entire block from `// --- MONOREPO-ONLY ADAPTATION` to the end of `AddJwtBearer()` and the `ForwardDefaultSelector`. Without it, the shell's JWT is rejected and no monorepo user can authenticate. **Keep both `context.Fail(...)` calls**: until 2026-12-07 an unmatched token was left authenticated with its own claims, so its `sub` was read as a local `User_ID` (an unknown user, or a token with no name, got 200). Verified with scratch tests against upstream's `LeaveApiFactory`: unknown name -> 401, no name -> 401, wrong secret -> 401, known user -> signed in with the LOCAL user ID.
2. **XSRF bypass for JWT in ValidateAntiforgeryAsync** -- JWT requests don't carry XSRF cookies.
3. **environment.ts** -- `apiPrefix: '/leave-app/api'` (not bare `/api/`).
4. **LeaveAuthService** -- `core/leave-auth.service.ts` (replaces standalone's cookie-based AuthService).
5. **permissions.ts** -- uses `LeaveAuthService` instead of `AuthService`; `catchError` navigates to `HOME_URL` not `/login`.
6. **routes.ts** -- flat `LEAVE_ROUTES` without standalone shell/auth wrappers.
7. **JwtBearer package** in csproj and Directory.Packages.props.
8. **appsettings.Development.json** -- connection string shape, Kestrel port 5151, workers OFF.
9. **Every in-app route starts with `/leave/`** -- the shell mounts the module at `/leave`, so upstream's root-absolute links (`/dashboard`, `/no-access`, `/leave-management/...`, `/reports/...`, `/configuration/...`) must be prefixed in `routerLink`, `router.navigate`, `parseUrl`, `PAGES`, `HOME_URL`, `NO_ACCESS_URL` and `homeRedirect(...)`. Unprefixed, clicking Leave lands on the shell's home page (fixed 2026-12-07).
10. **Shell and POS-API registration** -- Leave card in `apps/shell/src/app/features/dashboard/dashboard.component.ts`; `leave` module and `Leave` role in `POS-API/ems-modules.ts` and `POS-API/sql/module-access.sql` (this is what puts LEAVE in Access Management).

---

## Pass-by-pass log

### 2026-12-07 -- Initial import (Pass 1)

**Source:** `origin/v3` @ `a28a412` (2026-11-30)
**Mode:** Initial import (libs/leave and LEAVE-API did not exist)

**Frontend:** 242 files copied to `libs/leave/src/lib` from `src/platinum-leave-client/src/app/`. Skipped standalone auth/login/shell. Created environment.ts, leave-auth.service.ts, permissions.ts (adapted), routes.ts, index.ts. All `/api/` URLs in production .ts files replaced with `environment.apiPrefix`. Spec files NOT adapted.

**Backend:** 259 files copied to `LEAVE-API/`. JWT bearer auth added. Connection string configured. PublishClientApp target removed.

**Shell:** 6 touch points updated (tsconfig, app.routes, proxy.conf, server.js, shell.component nav + module detection).

**Verification:**
- `dotnet build -c Release LEAVE-API/Platinum.Leave.Api` -- 0 errors, 0 warnings
- `tsc --noEmit -p apps/shell/tsconfig.app.json` -- 0 errors
- Upstream unit tests: 829 passed, 0 failed, 163 skipped (database integration), 992 total
- `grep '/api/' libs/leave/src/lib` (non-spec) -- 0 matches
- Nav comparison: shell leaveNavGroups matches standalone sidebar shell.ts 1:1 (7 groups, 20 items)
- **Live end-to-end NOT exercised** (the API was not started against a real database per hard rules)

**Needs human decisions:**
- Database scripts 00-27 must be applied by a DBA
- Script 00 is destructive to legacy EMS Leave Setup page
- Payroll overlap with HR & Payroll V3 migration needs confirmation
- Pipeline: Leave_API job needed in azure-pipelines.yml
- Auth adaptation needs sign-off
- POS-API needs 'leave' as a grantable module code

**Last-synced standalone commit:** `a28a412fb3c08db2081a5409a7fb8dd472b5398e`

### 2026-12-07 -- Incremental sync (Pass 2)

**Source:** `origin/v3` @ `a28a412` (unchanged since Pass 1)
**Mode:** Incremental sync -- no-op (source commit identical to last-synced)

**Result:** No files changed. The monorepo is already in sync with `origin/v3`.

**Verification (re-run to confirm current state):**
- `dotnet build -c Release LEAVE-API/Platinum.Leave.Api` -- 0 errors, 0 warnings
- `tsc --noEmit -p apps/shell/tsconfig.app.json` -- 0 errors
- Upstream unit tests: 829 passed, 0 failed, 163 skipped (database integration), 992 total (run with SDK 10.0.102 + CA1707 suppression; upstream requires 10.0.202)
- `grep '/api/' libs/leave/src/lib` (non-spec) -- 0 matches
- Nav comparison: shell leaveNavGroups matches standalone sidebar shell.ts 1:1 (7 groups, 20 items)
- Auth bridge: JWT bearer scheme with context.Fail() verified, GLOBAL_JWT_PREFIXES includes /leave-app/api/
- All shell touch points confirmed: tsconfig alias, app.routes, proxy.conf, server.js, shell.component, dashboard card, POS-API module/role, azure-pipelines.yml Leave_API job
- **Live end-to-end NOT exercised** (per hard rules)

**Resolved since Pass 1:**
- Pipeline: Leave_API job now exists in azure-pipelines.yml
- POS-API: 'leave' module code and 'Leave' role are registered

**Still needs human decisions:**
- Database scripts 00-27 must be applied by a DBA
- Script 00 is destructive to legacy EMS Leave Setup page
- Payroll overlap with HR & Payroll V3 migration needs confirmation
- Auth adaptation needs sign-off
- .NET SDK 10.0.202 not installed locally (10.0.102 used; build passes via rollForward but tests need CA1707 suppression)

**Last-synced standalone commit:** `a28a412fb3c08db2081a5409a7fb8dd472b5398e`

### 2026-12-07 -- Fix: screens with date fields were blank (do not revert)

`libs/leave/src/lib/routes.ts` now wraps the pages (`LEAVE_PAGES`) in `LEAVE_ROUTES` with the date providers the
standalone registers in `app.config.ts` (`provideNativeDateAdapter`, `DayFirstDateAdapter`, `MAT_DATE_LOCALE`)
plus `MatDialog`, so dialogs use the same adapter. Keep this wrapper on every sync.
