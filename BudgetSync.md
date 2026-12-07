# BudgetSync — Standalone → Monorepo Sync Playbook (Budget module)

Reusable process + prompt for pulling frontend/backend updates from the Budget module's
standalone repo into `Platinum-v3_1` **without losing monorepo-only adaptations** (shared auth
wiring, proxy paths, Azure DB connections, deploy config). Adapted from the general playbook
first used for the Overtime sync — this version is focused on **Budget** as the active module.

**Standalone source:** `C:\Repos\Budget-Management`
**Monorepo frontend:** `libs/budget/src/lib`
**Monorepo backend (deployed):** `BUDGET-APP/PlatinumBudget.Api`

---

## Known structure (verified 2026-08-07)

| | Standalone | Monorepo |
|---|---|---|
| Frontend source | `Budget-Management/platinum-budget-ui/src/app` | `libs/budget/src/lib` |
| Backend source | `Budget-Management/PlatinumBudget.Api` | `BUDGET-APP/PlatinumBudget.Api` |
| API base config | `platinum-budget-ui/src/app/api-base-url.interceptor.ts` reads `environment.apiBaseUrl`, prepends it to any `/api`-prefixed request | `libs/budget/src/lib/environment.ts` → `{ production: false, apiPrefix: '/budget-app' }` (services prepend `apiPrefix` manually — the standard monorepo `apiPrefix` convention, see `MASTER.md`) |
| Auth stack | **None found** — no `auth.service.ts`, guard, or login component under `platinum-budget-ui/src/app` | None (rides on the shell's shared `@platinumv3/shared/auth`, same as every other module) |

⚠️ **Important caveat — a second frontend copy exists in the monorepo.** `BUDGET-APP/platinum-budget-ui`
is a full standalone-style Angular app checked into the monorepo (its own `angular.json`,
`proxy.conf.json`, etc.) — it is **not** what the shell actually serves. Per `MASTER.md`: *"the
`*-UI` / `*-APP` folders at the repo root are the original standalone apps... The live monorepo UI
is `apps/shell` + `libs/*`."* So:
- **Sync target for frontend logic = `libs/budget/src/lib`** (this is what `apps/shell` lazy-loads).
- `BUDGET-APP/platinum-budget-ui` is a legacy/reference copy — do not treat changes there as "the
  monorepo state" when diffing; if it's genuinely stale/unused, flag it for cleanup rather than
  silently syncing into it.
- **Backend sync target = `BUDGET-APP/PlatinumBudget.Api`** — this one IS live; it's what
  `azure-pipelines.yml`'s `Budget_API` job publishes to `Platinum-V3-Budget-Postgres-API`.

**Good news vs. Overtime:** Budget has **no standalone auth stack to skip** — there's no
`auth.service.ts`/guard/login component in the standalone frontend at all, so step 2 of the
general process (skip the standalone's own auth stack) is a non-issue for this module. Just
confirm that hasn't changed before syncing (a search for `auth`/`guard`/`login` files should still
come back empty).

---

## The reusable prompt (Budget-filled)

Paste this back when you want to run the sync:

```
Focus on the Platinum-v31 code. Update the Budget module (frontend at libs/budget/src/lib,
backend at BUDGET-APP/PlatinumBudget.Api) with the latest code from
C:\Repos\Budget-Management (frontend: platinum-budget-ui/src/app, backend: PlatinumBudget.Api).

Follow this process:
1. Compare the standalone tree against the monorepo tree file-by-file (core/services,
   models, pages, Controllers, Services, Data, DTOs, etc.) — build three lists: files ONLY in
   standalone (new), files ONLY in monorepo (adaptations — do not remove), and common files
   that differ (candidates to sync).
2. Confirm the standalone frontend still has no auth stack of its own (search for
   auth.service.ts / guard / login component under platinum-budget-ui/src/app). If one now
   exists, do NOT copy it — this module must keep reading the signed-in user + token from the
   shared @platinumv3/shared/auth AuthService, never a module-local or standalone auth service.
3. Preserve known monorepo-only adaptations — see the checklist below (fill in as discovered
   this sync), especially:
   - libs/budget/src/lib/environment.ts (`apiPrefix: '/budget-app'`) — do not replace with the
     standalone's environment.ts / apiBaseUrlInterceptor pattern.
   - BUDGET-APP/PlatinumBudget.Api's appsettings (Azure Postgres connection) — do not overwrite
     with the standalone's local/dev connection string.
   - Any non-fatal startup-seeding pattern already in Program.cs — do not switch to a fail-fast
     equivalent from the standalone.
4. For files that ARE synced, fix import paths for the monorepo (environment.ts import depth,
   @platinumv3/shared/* references, relative paths) — do not just copy standalone paths verbatim.
5. After copying, type-check the shell (frontend: tsc --noEmit against
   apps/shell/tsconfig.app.json) and dotnet build BUDGET-APP/PlatinumBudget.Api (backend) to
   confirm everything compiles before declaring done. Then ALSO grep for bare, no-trailing-slash
   API base URLs (e.g. `grep -rn "'/api'" libs/budget/src/lib` — exact string, not `'/api/`) —
   these compile fine but silently route to the wrong backend at runtime and won't be caught by
   tsc/dotnet build. Finally, spot-check at least one data-bearing page end-to-end: curl a backend
   endpoint directly, then confirm the same data renders in the browser through the shell proxy.
   A clean build is necessary but not sufficient.
6. Give me a summary: files added, files updated, files skipped (and why), and any new backend
   services/migrations that need wiring into Program.cs / module registration (using a
   non-fatal, don't-crash-if-it-fails seeding pattern, matching the rest of this repo).
7. Don't touch anything outside Budget's frontend/backend folders unless a shared file
   genuinely needs a fix — and flag that separately before changing it. Do NOT sync into
   BUDGET-APP/platinum-budget-ui — that copy is not what the shell serves (see caveat above);
   flag it for cleanup instead if it looks stale.
8. Update this file's checklist with anything new you preserved or discovered, so the next
   Budget sync doesn't have to re-derive it.
```

---

## Budget adaptation checklist — fill in as each sync happens

### First sync — completed 2026-08-12

**Frontend** (39 new page files, 95 refreshed common files — models/services/pages):
- Confirmed: standalone still has no auth stack. Nothing skipped for that reason.
- New features pulled in: `adjustments/{request,capture,approve}`, `budget-approval/{approve-draft,approve-final}`,
  `virement-approval-levels`, `virement-approvals`, `budget-strings/virement-string`,
  `projects/{export-original-budget,export-adjustment-budget,import,register,zero-budget,grid}` (+
  `projects/grid/project-capture-dialog.component.ts`, a dialog not a route), `core/services/active-year.service.ts`.
- `routes.ts` — repointed 7 routes that were placeholders (`ProjectsPlaceholderPage`) to the real
  new pages (`projects/export-original-budget`, `projects/export-adjustment-budget`, `projects/import`,
  `projects/register`, `projects/zero-budget`, `budget-approval/approve-draft`, `budget-approval/approve-final`),
  and added new routes for `projects/grid`, `virement-approval-levels`, `virement-approvals`,
  `budget-strings/virement`, `adjustments/request|approve|capture|capture/:id`. Left `projects/cp3-sync`
  on the placeholder — standalone has no such feature.
- **Import-path convention confirmed and applied**: standalone's flat `services/`, `models/` map to
  monorepo's `core/services/`, `core/models/`. When applying this via a blind regex sub across the whole
  tree, files that are THEMSELVES inside `core/services/`/`core/models/` (i.e. `api.service.ts`,
  `active-year.service.ts`) get a bogus double `core/` prefix on their sibling imports (`../core/models/...`
  instead of `../models/...`) — the regex can't tell "am I already inside core/". **Always grep
  `from '../core/(services|models)/'` inside `core/services/` and `core/models/` after a bulk sync and
  fix those specific files** (only 2 affected this time: `api.service.ts`, `active-year.service.ts`).
- **Raw `/api/...` HTTP calls**: several files call `this.http.get/post('/api/...')` directly instead of
  through `ApiService`/`ConstantsApiService` (found in `active-year.service.ts`, `constants-api.service.ts`,
  `adjustment-capture.page.ts`, `project-capture.page.ts`, `project-budgets-grid.page.ts`,
  `project-capture-dialog.component.ts`, `projects-list.page.ts`). The standalone relies on its own
  `api-base-url.interceptor.ts` (not present in the monorepo) to rewrite these at runtime. **Always
  `grep -rE "\.(get|post|put|delete)<.*>\('/api/"` across changed/new files and rewrite the literal prefix
  to `/budget-app/api/`** — otherwise the call silently hits the shell's `/api` prefix (routed to the
  Assets backend) instead of Budget's.
- ⚠️ **`core/services/api.service.ts` itself had `private base = '/api';`** (no trailing slash) — this is
  the base URL used by **nearly every API call in the entire Budget module** (financial years, dashboard,
  budget versions, tariffs, creditors, HR/payroll — everything routed through `ApiService`). It came from
  the standalone verbatim (same reliance on its interceptor). **The grep pattern above (`'/api/` with a
  trailing slash) does NOT catch this** — `'/api'` has no trailing slash since it's a bare prefix
  concatenated later via template literals (`` `${this.base}/dashboard/cfo` ``). This one slipped through
  the entire first sync undetected because `dotnet build` and `tsc --noEmit` both pass clean regardless —
  it's a pure runtime routing bug, not a compile error. **Symptom:** every page in the module silently
  shows "no data available" even though the backend has complete, correct data (confirmed by curling the
  backend directly and getting real results while the UI showed nothing). **Always additionally
  `grep -rn "'/api'" libs/budget/src/lib` (exact string, no trailing slash) after every sync** — fix to
  `'/budget-app/api'`. This class of bug (a bare/no-slash base-URL literal) is worth checking in every
  module sync, not just Budget's.
- `BUDGET-APP/platinum-budget-ui` — **confirmed stale, not synced into**. Left untouched; flagging again
  for a future cleanup decision (delete vs. keep as historical reference) — not resolved this sync.

**Backend** (`BUDGET-APP/PlatinumBudget.Api`):
- 10 new files copied wholesale: `Controllers/{BudgetApprovalController,BudgetUsersController,
  DiagnosticsController,ProjectImportController,VirementApprovalLevelsController,
  VirementApprovalsController,VirementPolicyVersionController,ZeroBudgetImportController}.cs`,
  `Models/{CouncilBudgetApproval,ProjectImportBatch}.cs`.
- 16 changed files copied wholesale (no monorepo-specific content found in any of them):
  8 controllers, 2 DTOs, 6 models (`BillingBudget`, `BudgetString`, `CreditorsBudget`, `EmsConst`,
  `Project`, `VirementRequest`).
- **`Models/EmsPlan.cs`** — standalone RENAMED/REDESIGNED `Plan_ProjectFunctions` → `Plan_ProjectScoaFunds`,
  `Plan_ProjectFund` → `Plan_ProjectScoaRegions`, `Plan_ProjectFundYear` → `Plan_ProjectScoaItem` (different
  schemas, not just renames), and dropped `Plan_ProjectRegions` entirely. The monorepo-only
  `Controllers/ProjectFundingController.cs` depends on the OLD 4 classes — **took standalone's file as the
  base (brings in all new classes) and re-appended the 4 old classes at the end**, marked with a
  "monorepo-only, do not remove" comment. Same treatment needed for `Data/BudgetDbContext.cs` (re-added the
  4 matching `DbSet<>` lines) and `Program.cs` (re-added the matching `CREATE TABLE IF NOT EXISTS` blocks).
- **`Program.cs`** — the single highest-risk file in this sync (monorepo 3487 lines / standalone 5180
  lines, almost entirely inline SQL schema/seed). Monorepo carries THREE deploy-critical adaptations that
  must survive every future sync, none of which exist in the standalone:
  1. **Async background init** (`_ = Task.Run(async () => { try { ... } catch { ... } });` wrapping the
     entire schema/seed block) instead of a synchronous `using (var scope = ...) { ... }` at startup —
     fixes an Azure 503 "Application Error" caused by the health-probe timing out before EnsureCreated +
     164MB seed finished. **Never let a sync revert this to a synchronous block.**
  2. **Connection-string parsing**: `Uri.UnescapeDataString(...)`, `Split(':', 2)`, and 5 SSL modes incl.
     `Trust Server Certificate=true` — more robust than the standalone's simpler unescaped/2-mode version.
     **Keep the monorepo's version.**
  3. **Dynamic port binding** at the very end: `WEBSITE_SITE_NAME` check → `PORT` env → `8080`
     (Azure)/`3001` (local) — replaces the standalone's hardcoded `app.Run("http://0.0.0.0:5000")`.
     **Never take the standalone's hardcoded port.**
  Also monorepo-only and preserved: `app.MapGet("/api/health/db", ...)` (not in standalone at all).
  Merge technique used: spliced monorepo's head (through the first identical `ALTER TABLE Projects ADD
  COLUMN IsRegistered` line) + standalone's body from its next line through `await SeedData.SeedAsync(db);`
  + monorepo's tail (from `Console.WriteLine("...complete")` to EOF) — then re-inserted the 4
  `Plan_ProjectFunctions/Fund/FundYear/Regions` `CREATE TABLE` blocks (extracted verbatim from the old
  monorepo file) next to their standalone-schema neighbours. Verified via `dotnet build` (0 errors) —
  **always rebuild after touching this file, do not trust a visual read alone.**
- **`.csproj`** — kept the existing `SeedSystemConstants.sql` publish-exclusion (164MB file, comment
  explains why); added the 3 new *small* seed files (`SeedConstDepartment.sql` 3.5KB,
  `SeedConstDivision.sql` 55KB, `SeedConstProjectItem.sql` 1.2MB) as normal `Content` items — small enough
  to ship in publish, no exclusion needed. Added `Microsoft.Data.SqlClient` package (needed by the new
  `DiagnosticsController`, which tests connectivity to an external SQL Server "MBM" system).
- **`appsettings.json`** — kept the existing Azure Postgres logging config; added
  `ConnectionStrings:MBM` (external SQL Server diagnostic target for `DiagnosticsController`'s
  `/api/diagnostics/mbm-connection` — read-only, lists table names, no writes). Note: this embeds a
  plaintext credential in source, consistent with this repo's existing convention (e.g. `ems-db.ts`
  defaults) — not a new practice introduced by this sync, but worth flagging if the convention ever changes.
- Copied the 3 new seed `.sql` files into `Data/`.
- Verified: `dotnet build -c Release` → 0 errors.

**Verification commands used** (repeat every sync):
```
dotnet build -c Release --nologo   # from BUDGET-APP/PlatinumBudget.Api
node node_modules/typescript/bin/tsc --project apps/shell/tsconfig.app.json --noEmit
```

### Post-sync fixes discovered running against a genuinely fresh/empty Azure Postgres `Budget` DB

Two real bugs found in the standalone's own inline SQL schema/seed block (not introduced by the
sync — confirmed present verbatim in `C:\Repos\Budget-Management`'s own `Program.cs` too), fixed
directly in the monorepo's `Program.cs`:
1. `CREATE TABLE ""User_UserDetail""` was declared ~600 lines AFTER other tables that
   `REFERENCES ""User_UserDetail""(...)` via FK — moved the whole table block earlier, immediately
   before its first referencing table (`Const_VirementApprovalRangeHeader`).
2. A bootstrap `INSERT INTO ""Const_VirementApprovalRangeHeader""` hardcodes `CapturerID = 2`,
   assuming a `User_UserDetail` row with that ID already exists — it never does on a fresh DB (real
   users come from the EMS/POS integration, not this script). Added an idempotent
   `INSERT INTO ""User_UserDetail""` seeding two placeholder system rows (so auto-increment lands on
   IDs 1 and 2) right after the table is created.

**A full topological-order audit found 91 total FK-ordering violations** across the ~1300-line
Const_/Payroll_ mirror-table section (lines ~3700–5000) — only the 2 above were fixed (they were
blocking startup); the rest were **not** fixed, by the user's explicit choice (2026-08-12): don't
chase the standalone's bootstrap-script bugs further, don't restore the standalone's real
`pg_dump` exports (`Budget_export_20260409_125328.sql`, `platinum_budget_dump.sql.gz` — both exist
in `C:\Repos\Budget-Management` and contain the standalone's actual seeded data matching its live
dashboard) into the shared Azure `Budget` DB either. **Net effect: on a truly empty DB, the
background schema/seed init will still hit one of the remaining 91 ordering bugs and stop partway
through — non-fatally (the app stays up per the Task.Run/try-catch pattern), but most Const_/Payroll_
mirror tables and dashboard data will be missing.** If a future session needs this data, the fastest
fix is almost certainly restoring the more recent dump (`platinum_budget_dump.sql.gz`, Jun 24) into
the Budget DB rather than continuing to hand-patch the ordering bugs — ask the user first, it's a
write to shared Azure infrastructure.

**Connection config**: Budget's `Program.cs` reads `Environment.GetEnvironmentVariable("DATABASE_URL")`
first, now falls back to `builder.Configuration.GetConnectionString("BudgetDb")` (added this sync,
mirrors Overtime's pattern) — so `appsettings.Development.json` now has a `ConnectionStrings:BudgetDb`
key with the Azure `Budget` DB's connection string, and Budget no longer needs a manually-exported
`DATABASE_URL` for local runs. Production/Azure deploy is unaffected (still gets `DATABASE_URL` from
the App Service's own Application Settings, which takes priority).

### The real root cause of "dashboard shows no data" — `api.service.ts`'s bare `/api` base

After all of the above, the dashboard **still** showed "No data available" everywhere. Root-caused by
comparing the backend directly (`curl http://127.0.0.1:3001/api/dashboard/cfo` → full correct data,
R353.5M total budget etc., matching the standalone's live dashboard exactly) against the browser (empty).
This proved the DB/seed state was a red herring for this specific symptom — the actual bug was the
`core/services/api.service.ts` bare-`/api`-base issue described above in the Frontend section. Fixed by
changing `private base = '/api';` → `private base = '/budget-app/api';`. **This was the single highest-
impact bug in the whole sync** — it silently broke every page in the module while `dotnet build` and
`tsc --noEmit` both stayed green, and would have been very easy to miss without directly diffing a
backend curl response against what the UI rendered.

**Lesson for every future module sync**: passing `tsc --noEmit`/`dotnet build` proves the code compiles,
**not** that it's wired to the right backend at runtime. After a sync, always spot-check at least one
data-bearing page end-to-end (curl the backend endpoint directly, then confirm the same data renders in
the browser through the shell proxy) — don't stop at "it builds."

### Second gap found (2026-08-14): shell sidebar nav silently drops items even when routes/pages/backend are fully synced

Found via a user screenshot of the standalone's sidebar: 4 nav items under a **"Virements"** sub-group
(`Virement Approval Levels`, `Virement Policy`, `Virements`, `Virement Approvals`) were missing from the
monorepo's Budget sidebar. Investigation showed this was **not** a sync gap in the module itself —
`libs/budget/src/lib/routes.ts`, all 4 `pages/virement-*` components, and all 4
`BUDGET-APP/PlatinumBudget.Api/Controllers/Virement*Controller.cs` backend controllers were already fully
synced and correct. The only gap was `apps/shell/src/app/layout/shell.component.ts`'s `budgetNavGroups`
array — 2 of the 4 items (`Virement Approval Levels`, `Virement Approvals`) were never added as nav
entries at all, and the other 2 (`Virements`, `Virement Policy`) were added as flat top-level `items`
instead of being nested under a `"Virements"` `subGroup`, unlike the standalone's collapsible sub-panel
structure (`platinum-budget-ui/src/app/app.html`, `mat-expansion-panel` nested inside the outer panel).

**Why this is easy to miss**: the shell's nav config lives entirely OUTSIDE `libs/budget` — in
`apps/shell/src/app/layout/shell.component.ts`, a monorepo-only file with no standalone equivalent to
diff against directly. A sync that only walks `libs/budget/**` and `BUDGET-APP/**` (routes, pages,
controllers) will report 100% complete while whole nav sections are invisible in the UI. `tsc --noEmit`
also stays green — a route/page/controller can be fully correct and unreachable from the sidebar.

**Checklist addition for every future Budget sync (and every module sync in general)**: after confirming
routes/pages/controllers are synced, always diff the **standalone's nav/menu template** (for Budget:
`platinum-budget-ui/src/app/app.html`) against `apps/shell/src/app/layout/shell.component.ts`'s
`budgetNavGroups` (or the equivalent nav array for other modules) item-by-item — including nesting
structure (flat `items` vs `subGroups.children`), not just "does a route exist for this label." A route
existing is necessary but not sufficient for a user to ever reach the page.

### Third pass (2026-08-14): full nav audit found 3 more gaps in "Budget Management" — none in the other 4 groups

After fixing Virements, a full group-by-group diff of every `budgetNavGroups` entry against
`platinum-budget-ui/src/app/app.html` found the "Budget Management" group still had 3 more gaps (all
inside its `subGroups`, none in its flat `items`). **"Billing Budgeting", "Creditors Budgeting", "HR &
Payroll Budgeting", and "Monitoring" all matched the standalone exactly** — the nav-drift problem was
concentrated entirely in "Budget Management", likely because it's the group that grew the most `subGroups`
nesting during the original sync.

1. **"Project Budgets Grid" missing from the `Projects` subGroup** — route `/projects/grid` and
   `ProjectBudgetsGridPage` already existed (`routes.ts` L17); pure nav-wiring gap, fixed by adding the
   item (icon `grid_on`, matching standalone).
2. **Entire "Adjustments" subGroup missing** (`Request Adjustment` → `/adjustments/request`,
   `Approve Adjustment Budget` → `/adjustments/approve`) — both routes/pages already existed; pure
   nav-wiring gap, fixed by adding the subGroup. Note: `routes.ts` also has unused
   `adjustments/capture` / `adjustments/capture/:id` routes with no nav entry in either app — left
   as-is (not in standalone's nav either, so not a gap, just an unlinked page — leave alone unless a
   future standalone diff shows it should be reachable).
3. **"mSCOA Strings" was a flat single item** (`/budget-strings`) instead of the standalone's 7-child
   sub-panel (Tabled Budget, Original Budget, Tabled IDP, Original IDP, Adjustment Budget, Adjustment
   IDP, Virement). Initially looked like a deeper gap (6 of the 7 sub-routes didn't exist in
   `routes.ts`), but turned out to be trivial: `StringsListPage`
   (`libs/budget/src/lib/pages/budget-strings/strings-list.page.ts`) already derives which mSCOA string
   type to show from **the last URL segment** (`STRING_TYPE_MAP` keyed by `tabled-budget`,
   `original-budget`, etc. — `ngOnInit` reads `this.router.url.split('/')` L166-168), so it's a fully
   generic single component. Fixed by adding 6 more `routes.ts` entries that all point at the same
   `StringsListPage` with different path segments, then nesting all 7 under an `mSCOA Strings` subGroup
   in the shell nav (removing the old flat `/budget-strings` item, which resolved to a useless
   `STRING_TYPE_MAP` fallback since `'budget-strings'` isn't a key in that map).
   **Lesson**: before concluding "page doesn't exist, needs to be built," check whether an existing page
   already reads a route param / URL segment generically — the standalone's per-item routes and the
   monorepo's consolidated component aren't necessarily in conflict.

**Verification for this pass**: `tsc --noEmit` (0 errors) + live browser check — expanded each fixed
subGroup via `document.querySelector('nav')` and confirmed all labels render, then clicked into
"Tabled IDP (PRTA)" and confirmed the page renders `National Treasury - NT SCOA String (Tabled IDP
(PRTA))` (i.e. `STRING_TYPE_MAP` resolved the new route segment correctly, not just "route exists").

### Fourth pass (2026-08-14): nested subGroup icons never rendered + icon/item mismatches vs standalone

User compared screenshots of "Budget Management → Projects" side by side: standalone (green) showed a
distinct `mat-icon` next to every item; monorepo (red) showed plain text with no icons at all, plus an
extra "CP3 Project Sync" item the standalone doesn't have. Two separate bugs, both in
`apps/shell/src/app/layout/shell.component.ts`:

1. **Template bug, not a data bug**: the nested `subGroup.children` (the "sub-sub-item" level — i.e.
   every item inside `Projects`, `Budget Approval`, `Virements`, `Adjustments`, `mSCOA Strings`) template
   row never rendered a `<mat-icon>` at all — only the flat `group.items` and `subGroup` header levels
   did. This was a **pre-existing gap**, not something introduced by this sync — `Projects` and `Budget
   Approval` already had icon values set in the data array before this session touched anything, they
   just silently never displayed. Fixed by adding `<mat-icon class="nav-icon">{{child.icon}}</mat-icon>`
   to the child template (the interface already declared `icon: string` on `children[]`, so no data
   model change needed — pure template fix).
   **Lesson**: when a nav item "has no icon" in the UI, check whether the *data* has an icon (it may) before
   assuming icons are missing from the config — the render template itself can be the actual gap, and a
   correct-looking nav array can still render wrong.
2. **Icon/item mismatches vs standalone**: several `Projects` icons didn't match
   `platinum-budget-ui/src/app/app.html` at all — `Project Budgets` was `folder` (standalone: `table_chart`),
   `Export Original/Adjustment Budget` were `file_download`/`tune` (standalone: `download` for both),
   `Import Projects` was `file_upload` (standalone: `upload`), `Add Zero Budget Items` was `exposure_zero`
   (standalone: `add_circle_outline`); `Budget Approval → Approve Final` was `check_circle` (standalone:
   `verified`). All corrected to match exactly. Also removed **"CP3 Project Sync"** — present in a
   *vendored copy* of the standalone at `BUDGET-APP/platinum-budget-ui/src/app/app.html` (leftover from
   the original sync, not the live app) but absent from the real standalone at
   `C:\Repos\Budget-Management\platinum-budget-ui\src\app\app.html` and from the user's own screenshot.
   Left the `/projects/cp3-sync` route itself in `routes.ts` (harmless, unlinked) rather than deleting it,
   consistent with how the unused `adjustments/capture` routes were already handled.
   **Lesson**: `BUDGET-APP/platinum-budget-ui` in this repo is a **vendored snapshot**, not the
   authoritative standalone — always diff against `C:\Repos\Budget-Management\platinum-budget-ui`
   (the real, currently-maintained standalone) or the user's own screenshot when the two disagree.

**Verification**: `tsc --noEmit` (0 errors) + live browser check — read each rendered
`.nav-sub-group-items a.sub-sub-item`'s `mat-icon` text + label via `querySelectorAll` and confirmed all
7 Projects children now show the correct icon and no "CP3 Project Sync" entry remains.

### Fifth pass (2026-08-15): the known `.tab-content{display:none}` global CSS leak also hits Budget

User screenshotted the Reports page's "Budget Overview" tab completely blank (no revenue/expenditure
cards, no classification tables) next to the standalone showing full content. The version dropdown and
tab labels were correct — only the tab body was empty. `get_page_text`/`innerText` showed nothing, but
`textContent`/`outerHTML` showed the cards WERE in the DOM with correct data (`R 0` etc, matching the
standalone's own zero values) — that mismatch (present in DOM, absent from rendered text) is the signature
of a CSS visibility problem, not a data or `*ngIf` problem. `getComputedStyle` on `.tab-content` and its
ancestor chain confirmed `display: none`.

Root cause: this is the **same pre-existing global CSS leak already documented for AFS** —
`libs/payroll/src/lib/_payroll-global.css` ships an unscoped `.tab-content { display: none; }` rule that
applies to every module, not just Payroll (see `MASTER.md` L241, `AFS-SYNC-PROMPT.md` L80,
`PAYROLL-SYNC-PROMPT.md` L99, and the several `libs/afs/**` component CSS files that already carry a
`display: block` override with the same explanation comment). Budget was never patched for it. Found via
`grep -rn "\.tab-content\s*{" libs/budget` — **4 files** were affected (all use a `.tab-content` class in
their template but never override `display`):
- `pages/reports/reports.page.ts` (inline `styles: []` — the one from the screenshot)
- `pages/projects/projects-list.page.scss`
- `pages/adjustments/request/request-adjustment.page.scss`
- `pages/hr-payroll/variable-benefits/variable-benefits.page.scss` (had no `.tab-content` rule at all,
  relying entirely on the global default)

Fixed all 4 with the same `display: block` override pattern already established in `libs/afs`. **Gotcha
hit while fixing `reports.page.ts` specifically**: it's a `.ts` file whose CSS lives inside a JS template
literal (`` styles: [`...`] ``) — a backtick inside an explanatory comment (`` `.tab-content{display:none}` ``)
silently closes the outer template literal early, producing a `TS1005: ',' expected` error one line later
that looks unrelated to the actual mistake. Use plain-text backtick-free wording in comments inside any
`styles: [`...`]` block.

**Checklist addition for every future module sync**: `grep -rn "\.tab-content\s*{" libs/<module>` (or
`class="tab-content"` in templates without a matching CSS rule) as a standing check — any hit needs a
`display: block` override, since the payroll leak silently affects the whole monorepo regardless of which
module a page belongs to. This is a structural gap in `libs/payroll/_payroll-global.css` itself (scoping it
properly would fix every module at once instead of requiring a per-page patch), flagged here but out of
scope to fix during a Budget sync.

**Verification**: `tsc --noEmit` (0 errors) + live browser check on all 4 fixed pages — read
`document.querySelector('main').innerText` (not just DOM presence) after each fix to confirm content is
actually *visible*, not merely present. Reports now shows all 4 overview cards + both classification
section headers; Projects, Adjustments/Request, and Variable Benefits & Travel all render their
tab/KPI content correctly.

### Status as of 2026-08-19

All 5 passes above are committed (`0a1ff6e`, `4eb5f82`, `15ae04c`, `f887490`); working tree is clean.
Budget's frontend (`libs/budget`), backend (`BUDGET-APP/PlatinumBudget.Api`), and the shell's
`budgetNavGroups` are believed fully in sync with the standalone as of this date — no further gaps found
since the fifth pass. The only recurring issue since has been the **Azure Postgres firewall / dynamic
outbound IP**, not a code gap — see `MASTER.md` §4.2 (now the canonical writeup, covering all modules,
not just Budget) and §7 for the exact restart commands. Budget's own startup DB init/seed is already
non-fatal (`[budget] Startup DB init/seed failed (non-fatal, API continues)`), so a firewall block never
requires a Budget-specific restart — it self-recovers once the IP is whitelisted, unlike Overtime (see
`MASTER.md` §4.2 for that asymmetry).

### Sixth pass (2026-08-25): standalone hadn't changed, but found 44 live bare-`/api` calls the earlier passes missed

Ran via `Platinum-v3-sync`'s automated queue (see that project's `CLAUDE.md`), not manually. **Standalone
had zero frontend changes and zero backend feature changes** since the 2026-08-19 status above (confirmed
via `git log --since=2026-08-19` on the standalone — only 2 commits, both a standalone-only Azure port-bind
fix superseded by monorepo's own already-better port logic; see the Program.cs entry below). Every one of
the 6 differing backend files and the ~49 flagged-different frontend files (out of 95 common files) reduced
to already-known, already-correct adaptations once diffed line-by-line — **except** one real, live bug:

- **44 bare `/api/...` HTTP calls across 4 files** were still routing to the shell's default `/api` proxy
  target (`localhost:3000` — the **Assets** backend, confirmed via `apps/shell/proxy.conf.json`) instead of
  Budget's own `localhost:3001` via `/budget-app/api`. This is the exact bug class documented above under
  "The real root cause of dashboard shows no data" — evidently the standing `grep -rn "'/api'" libs/budget`
  check from every prior pass only ever caught the bare-no-trailing-slash `'/api'` string (the
  `api.service.ts` base-URL bug), not the far more common `` `/api/... ``-with-trailing-content pattern
  inside individual page files that bypass `ApiService`/`ConstantsApiService` and call `this.http` directly.
  Affected: `pages/projects/capture/project-capture.page.ts` (18 calls — GET/POST/PUT/DELETE across
  IDP links, funding lines, project items, and the project-by-name lookup), `pages/projects/grid/
  project-budgets-grid.page.ts` (11 calls — PATCH on inline-edit fields, PUT/DELETE on SCOA
  item/costing/region/fund/function child records, POST ensure-project-item), `pages/projects/grid/
  project-capture-dialog.component.ts` (2 calls), `pages/adjustments/capture/adjustment-capture.page.ts`
  (1 call — the PUT branch of the project-capture ternary, which had NOT been fixed even though its sibling
  POST branch on the very next line had been). **Practical impact**: creating/editing an existing Plan
  Project, the entire Projects Grid inline-edit flow (SCOA item/costing/region/fund/function editing,
  budget-amount/months/grap-segment/credit-debit patches), and IDP-link management were all silently
  hitting the Assets backend (404 or wrong data) rather than Budget's. Fixed with a scoped
  `` s|`/api/|`/budget-app/api/|g `` across exactly those 4 files (verified no other `` `/api/ `` or
  `'/api/` usages remained anywhere in the live `libs/budget/src/lib` tree afterward — 2 more instances
  found only in `services/api.service.ts` / `services/constants-api.service.ts`, which are **dead, unused
  duplicates** of `core/services/api.service.ts` / `core/services/constants-api.service.ts`, see below —
  left as-is since fixing dead code has no effect).
  **Checklist correction for every future sync**: the bare-`/api` grep must be
  `grep -rE "\.(get|post|put|delete|patch)(<[^>]*>)?\(\`?'?/api/"` (covers all 5 HTTP verbs including
  `patch`, and both backtick-template and plain-string call syntax), not just the narrower `'/api'` and
  `'/api/` checks used previously — those miss most real instances.
- **Newly discovered dead code, not fixed (flagged only)**: `libs/budget/src/lib/services/` and
  `libs/budget/src/lib/models/` (flat, no `core/` prefix) are a **stale orphaned duplicate** of
  `core/services/`/`core/models/` — `services/api.service.ts` is dated 2026-04-22 (pre-dates the `core/`
  reorg), missing methods the real `core/services/api.service.ts` has (e.g. `getProjects` has no
  pagination), and has **zero import references anywhere in `pages/`/`features/`** (confirmed via repo-wide
  grep). Same for `models/budget.models.ts` vs `core/models/budget.models.ts`. Not part of the live app,
  not synced from standalone (standalone has no `core/` split, so there's no meaningful "standalone version"
  of this duplication to diff against) — flagged for a future cleanup decision (delete `services/`+`models/`
  top-level folders) rather than acted on, consistent with how the stale `BUDGET-APP/platinum-budget-ui`
  copy is already handled above.
- **`Program.cs`** (backend) — standalone's 2026-08-24 commits (`e3af6b5` "Fix API startup port to match
  Azure App Service probe", `ba0ad1f` "Fix build break: rename port variable to avoid CS0136 collision")
  landed a simpler port-binding fix (`WEBSITES_PORT ?? PORT ?? "8080"`, no separate local-dev fallback) for
  the same underlying Azure Oryx-ignores-`WEBSITES_PORT` problem the monorepo already solved more
  thoroughly (see the existing "Dynamic port binding" entry above — `WEBSITE_SITE_NAME` detection +
  `PORT` ?? 8080/3001, with a comment explaining Oryx's behavior). **Monorepo's version is a superset,
  correctly kept as-is** — no action, but noting it here so a future sync doesn't mistake this for a gap.
- No nav-array changes needed — standalone had no frontend commits since the fifth pass, and a structural
  read of `budgetNavGroups` confirmed all previously-fixed groups (Virements, Adjustments, mSCOA Strings,
  Project Budgets Grid) are still intact.
- Re-ran the `.tab-content` global-CSS-leak standing check (`grep -rn "\.tab-content\s*{" libs/budget` +
  a template-usage grep for `class="tab-content"` with no matching rule) — all 4 previously-fixed
  files still carry their `display: block` override, no new page introduces the class without one.

**Verification**: `dotnet build -c Release BUDGET-APP/PlatinumBudget.Api` (0 errors, built to a scratch
dir — the normal output was locked by an already-running dev instance on :3001, same as the Overtime sync
hit on :8099); `tsc --noEmit -p apps/shell/tsconfig.app.json` (0 errors); confirmed via
`apps/shell/proxy.conf.json` that `/budget-app/api/*` → rewritten to `/api/*` → forwarded to `:3001`
(Budget's own backend, confirmed live: `GET /api/health/db` → `{"status":"ok","db":"Budget","connected":true}`,
and `GET /api/ems/plan-project/plan-project?pageSize=5` — the exact endpoint the PUT-branch bug was on —
returned `200`) versus bare `/api` → `:3000` (Assets), concretely confirming both the bug's real impact
and the fix's correctness without needing to click through the actual shell UI.

### Seventh pass (2026-12-04): major standalone evolution — auth/audit actor, cost-reflective tariffs, property rates, external billing

Ran via `Platinum-v3-sync`'s automated worker. The standalone had significant new functionality since the
sixth pass:

**Backend — new subsystems synced:**
- **Auth/audit actor pattern**: Standalone added `BudgetControllerBase` (inherits `ControllerBase`),
  `IActorProvider` interface, `HttpSessionActorProvider` (reads from `HttpContext.User`), `[Authorize]`
  on all controllers, and `GetCurrentActor()` for audit trails. **Monorepo adaptation**: copied the
  infrastructure but `BudgetControllerBase.GetCurrentActor()` returns `"system"` as fallback instead of
  throwing (standalone throws). `[Authorize]` and `[AllowAnonymous]` attributes **stripped** because the
  monorepo's Program.cs has no auth middleware configured. Once POS JWT auth is wired into Budget's
  backend (see MASTER.md), add `[Authorize]` back — the actor resolution will automatically work.
- **Cost-reflective tariff methodology (BILB12)**: `CostReflectiveTariffModel`,
  `TariffImplementationPlan` models + `CostReflectiveTariffService` + BillingBudgetController endpoints.
- **Property rates (BILB2 / GRAP 23)**: `PropertyRatesProjection` model + BillingBudgetController
  endpoints (create, submit, approve, import CSV/XLSX) + frontend page + route + nav entry.
- **Billing budget string batches (BILB4)**: `BillingBudgetStringBatch` model + `IsPromoted` filter
  across ReportsController, ProjectsController (BILB4: only count promoted BillingBudget strings).
- **Scenario comparison snapshots**: `ScenarioComparisonSnapshot`, `ScenarioComparisonSnapshotLine`
  models for MFMA §17 auditability.
- **External billing integration**: `Integrations/ExternalBilling/` directory (11 files) +
  `ExternalConsumerDataController` — reads consumer data from EMS SQL Server via Dapper. Requires
  `EMSDatabase` connection string in appsettings (not yet configured).
- **New packages**: ClosedXML 0.104.2, CsvHelper 33.0.1, QuestPDF 2025.4.0, Dapper 2.1.35,
  EF Core InMemory 10.0.3.
- **HrPayrollCalculationService**: All calculate methods now accept `string actor = "system"` parameter
  for audit trails.

**Backend — NOT synced (standalone-only auth):**
- `Auth/CredentialStore.cs`, `Auth/JwtSettings.cs`, `Controllers/AuthController.cs` — standalone's own
  JWT auth setup. Monorepo uses POS-API JWT; these would conflict. Do not sync.
- `Microsoft.AspNetCore.Authentication.JwtBearer` package — not added to monorepo csproj.

**Frontend — new files synced:**
- `pages/billing/property-rates/property-rates.page.ts` (new page, 1224 lines)
- `core/services/external-consumer.service.ts` (adapted: uses `environment.apiPrefix` instead of
  standalone's `environment.consumerDataApiBaseUrl`)
- `core/models/external-consumer.models.ts` (verbatim copy)
- Route: `billing/property-rates` added to `routes.ts`
- Nav: "Property Rates (GRAP 23)" added to Billing Budgeting group in shell.component.ts

**Frontend — updated:**
- `core/services/api.service.ts`: 6 new property-rates methods added
- `core/services/constants-api.service.ts`: Added `finYearText` parameter to search methods,
  added `*ById` methods for 5 segment types, `searchScoaProjectConsolidated`,
  `getBudgetUsedScoaSegments`

**Frontend — NOT synced:**
- `pages/billing/consumers/consumers.page.ts` — standalone redesigned to use external billing API types
  (`ExternalConsumerService`). Monorepo still uses local `ConsumerCategory` tables. Requires the
  EMSDatabase connection string and a frontend migration to the new data source.
- Standalone's `auth.guard.ts`, `auth.interceptor.ts`, `auth.service.ts`, `login.page.ts` — new auth
  stack, NOT copied per monorepo auth policy.

**Verification**: `dotnet build -c Release` (0 errors), `tsc --noEmit` (0 errors), bare `/api/` grep
(only stale dead `services/constants-api.service.ts`), `.tab-content` overrides intact, nav audited.
Runtime spot-check not performed (curl/WebFetch denied in unattended mode).

### Eighth pass (2026-12-07): billing subsystem gaps from 7th pass — BILB4/5/6/28/29 guardrails, service rewrites, frontend billing pages

Ran via `Platinum-v3-sync`'s automated worker. No new standalone commits since the 7th pass (2026-12-04).
The 7th pass synced new subsystems (property rates, external billing, auth/audit actor pattern) but left
gaps in the billing subsystem's existing files — the services and pages that were rewritten in the
standalone with BILB guardrails, audit trails, and split-approval workflows.

**Backend — synced (service rewrites):**
- `BillingBudgetStringService.cs` — rewritten (124→433 lines): BILB4 approval gate, BILB28/29 mSCOA
  validation report, guardrails A.2/A.3/C.9/H.27/H.29. The old version had no validation or
  approval-gate logic.
- `RebateProjectionService.cs` — rewritten (129→165 lines): BILB5/6 indigent-vs-other rebate category
  tracking, guardrails D.16/B.7/E.20/E.17. Now reads from ConsumerCategoryServices instead of a
  flat hardcoded 15% indigent estimate.
- `RevenueProjectionService.cs` — rewritten (147→246 lines): GRAP 9/23 service-charge separation,
  guardrails E.20/C.12/C.13/H.26/B.5/B.6. Proper mSCOA code mapping via Section71_NTMapping.
- `TariffModellingService.cs` — added guardrail H.26 warnings + actor parameter.
- `DashboardService.cs` — added BILB4 `IsPromoted` filter (only promoted BillingBudget strings counted).
- `VirementService.cs` — added BILB4 `IsPromoted` filter across all 5 budget-string lookups.
- `ExpenditureModellingService.cs`, `ExpenditureProjectionService.cs`, `PlanningSpService.cs`,
  `DefinedBenefitService.cs`, `HrPayrollBudgetStringService.cs`, `CreditorsBudgetStringService.cs`,
  `HrPayrollCalculationService.cs` — synced for actor-parameter compatibility with updated controllers.
- `BillingBudgetDtos.cs` — added scenario-comparison snapshot DTOs, section reorganization.
- `BudgetString.cs`, `BillingBudget.cs` — model additions.
- Controllers (7 files) — synced with `[Authorize]`/`[AllowAnonymous]` stripped per monorepo auth policy.
- `BudgetDbContext.cs` — synced; 4 monorepo-only DbSet lines (Plan_ProjectFunctions etc.) preserved.

**Frontend — synced (billing page rewrites):**
- `pages/billing/draft-budget/draft-budget.page.ts` — major rewrite (345→648 lines): BILB4 string
  approval gate UI, BILB28/29 mSCOA validation button, integration status bar with property-rates
  and rebates approval counts, RouterLink for drill-through.
- `pages/billing/rebates/rebates.page.ts` — rewrite (338→572 lines): BILB5/6 split into Indigent vs
  Other tab views with separate approval workflows, audit trail section, return-for-revision.
- `pages/billing/revenue/revenue.page.ts` — rewrite (349→469 lines): audit trail section with
  history loading, action error banner, return-for-revision workflow.
- `pages/billing/scenarios/scenarios.page.ts` — rewrite (1100→1365 lines): error handling for
  WPB/electricity/sanitation/water project budget loading, snapshot comparison UI,
  AuthService reference removed (was only used for logout-on-401, not needed in monorepo).
- `core/services/api.service.ts` — added 25+ new methods: comparison snapshots, PDF download,
  rebate split-workflow (return/approve-all indigent/other), BILB4 budget-string-batch endpoints,
  BILB28/29 mSCOA validation, BILB12 cost-reflective tariffs, tariff scenario submit/return/reject,
  revenue projection return + audit history, rebate projection audit history. Auth methods (login,
  getMe, logout) removed. ConsumerCategory/ProjectedBill methods retained (monorepo-only).
- `core/models/budget.models.ts` — synced; `ConsumerCategory`, `ProjectedBill`, `ProjectedBillLine`
  re-added as monorepo-only types (consumers.page.ts depends on them).
- 4 new spec files: `scenarios.page.spec.ts`, `scenarios.page.project-budget.spec.ts`,
  `scenarios.page.snapshot.spec.ts`, `property-rates.page.spec.ts`.

**Nav audit — 3 fixes:**
- "Consumer Categories" → "Consumer Data" (standalone renamed), icon `groups` → `people`
- "Rebate Management" → "Rebates" (standalone label)
- Analytics icon `trending_up` → `insights` (matches standalone)

**Frontend — NOT synced (unchanged from 7th pass):**
- `consumers.page.ts` — still uses monorepo-only `ConsumerCategory` local tables; standalone
  redesigned to use `ExternalConsumerService`. Requires EMSDatabase connection string to migrate.
- Standalone's auth files (`auth.guard.ts`, `auth.interceptor.ts`, `auth.service.ts`, `login.page.ts`)

**Verification**: `dotnet build -c Release` (0 errors), `tsc --noEmit` (0 errors), bare `/api/` grep
clean (only stale dead `services/constants-api.service.ts`), `.tab-content` overrides intact, nav
audited and fixed. Runtime spot-check not performed (curl/WebFetch denied in unattended mode).

---

## Do not revert (fixed 2026-12-07, before the pass was committed)

- **Schema upgrades are not carried over by a code diff.** `EnsureCreated` does nothing on an existing database,
  so every new entity or column needs upstream's `ALTER ... IF NOT EXISTS` / `CREATE TABLE IF NOT EXISTS` statements
  in the monorepo `Program.cs` startup block. The 2026-12-07 pass brought the models but not the statements; they
  were ported from upstream `Program.cs` afterwards (a clean build does not catch this). On every pass, compare
  upstream's SQL statements with the monorepo's before reporting success.
- `CostReflectiveTariffModels.ReturnFlowPercent`, `WastewaterTreatedVolume` and `NetworkDemandKva` are nullable here
  (upstream's `NOT NULL` would reject the NULL that EF writes).
- `BillingBudgetController.PushToDraft` uses `GetCurrentActor()`, not a 401 on a missing session: this API has no
  authentication middleware, so upstream's check refuses every call and signs the user out of the shell.

## General principles (apply to every module, every sync — carried over from the general playbook)

- **Shared auth is non-negotiable.** `@platinumv3/shared/auth`'s `AuthService` is the single
  source of truth for the signed-in user + token in every module. Never reintroduce a
  module-local login flow, hardcoded user, or separate token source during a sync.
- **Non-fatal seeding only.** Monorepo backends run on Azure Postgres (one DB per module,
  shared server) — a seeder/migration step failing at startup must never crash the app. Reject
  any standalone pattern that fails fast on startup seed/migration errors.
- **Dev ports and proxy prefixes are monorepo-only.** `/<module>-app/api` prefixes in
  `apps/shell/proxy.conf.json`, and each backend's dev port, are never overwritten by a sync —
  they don't exist in the standalone at all.
- **Always verify before declaring done.** Frontend: `node node_modules/typescript/bin/tsc
  --project apps/shell/tsconfig.app.json --noEmit`. Backend: `dotnet build -c Release`.
- **Never bring in a standalone's session-cookie/global-auth-filter backend pattern**, if one
  is ever introduced upstream. Monorepo module APIs are called through the shell's proxy
  carrying the shared POS session — they are not meant to run their own login/session system.
- **The shell's nav config is a separate sync surface from the module itself.** Routes, pages,
  and backend controllers living inside `libs/<module>` / `<MODULE>-APP` can be 100% synced
  while `apps/shell/src/app/layout/shell.component.ts`'s nav array is still missing items or
  has the wrong nesting — there's no standalone file at that path to diff against automatically,
  so it must be checked explicitly. Always diff the standalone's nav/menu template against the
  shell's nav array item-by-item (including flat-vs-nested structure) as part of every sync.

---

## Prior module reference: Overtime (completed 2026-08-06)

The Overtime sync followed this same process and is fully documented (frontend + backend
adaptation checklist, including its standalone auth stack that had to be skipped and its
non-fatal seeder wiring) in git history — see the commit `overtime sync: pull latest module
code from standalone repo` and its parent commits for the full checklist if a future Overtime
re-sync needs it.
