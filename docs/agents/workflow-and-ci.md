# Workflow, CI and pull requests

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/workflow-and-ci.md`) and read only the sections you need.

## Changelog
- Update /CHANGELOG.csv with a new entry for each meaningful change. Create guid id, use current timestamp, and write short one sentence summary in each language (en, sk, de). This is the canonical source of truth for player-visible changes and is used to generate the in-game news feed.
- Changelog entries should have 3 to 10 words prefix description followed by a colon and a more detailed explanation. For example: "New building type - Media House: Added a new building type that produces media products and increases brand awareness."

## Build commands
```bash
# Frontend
cd projects/frontend
npm run dev          # Dev server on :5173
npm run build:client # Production build with SW (no type checking)
npm run build:ssr    # SSR build via Vite only (no type checking)
npm run build        # Full build: runs vue-tsc type-check + build:client + build:ssr (USE THIS for CI-equivalent validation)

# Backend
cd projects/Api
dotnet run           # API server
dotnet test ../Api.Tests  # Run integration tests

# Master frontend
cd projects/master-frontend
npm install
npm run dev          # Dev server on :5174
npm run lint
npm run test:unit
npm run build

# Master backend
cd projects/MasterApi
dotnet run           # API server on :44364
dotnet build

# Flutter app (requires Flutter SDK; see projects/flutter_app/README.md)
cd projects/flutter_app
flutter pub get
flutter analyze
flutter test
flutter run --dart-define=GRAPHQL_URL=http://localhost:44356/graphql
```

## Validation requirements before reporting completion
- For backend changes, do not stop at Debug-only targeted tests. Always run the workflow-equivalent Release pipeline locally:
  - `cd projects/Api && dotnet restore Api.slnx && dotnet build Api.slnx --configuration Release --no-restore && dotnet test Api.slnx --configuration Release --no-build`
- For any API entity/model change, also validate the restart upgrade path against an older database state before reporting completion. At minimum, migrate or create a database at the previous schema, run `AppDbInitializer.InitializeAsync()` on the updated build, and confirm the new columns/tables/indexes exist after the restart.
- For master-backend changes, run at least `cd projects/MasterApi && dotnet build` and, if you add tests later, run those too before reporting completion.
- **NEVER push with known failing tests.** If a test fails because of your change, you MUST fix it before pushing — even if the test appears "pre-existing" or "unrelated". An existing test that breaks under your new validation is evidence that the test data was invalid under the new rule; fix the test data, not the validation.
- For frontend changes that affect shipped UI, also run the workflow-equivalent frontend checks:
  - `cd projects/frontend && npm ci && npm run lint && npm run test:unit && npm run build`
- For master-frontend changes, run `cd projects/master-frontend && npm install && npm run lint && npm run test:unit && npm run build` before reporting completion.
  - **Lint must exit 0 (no errors) before pushing.** Run `npm run lint` explicitly after every frontend code change, not just at the very end. Common lint errors include unused destructured variables (e.g., `const { a, unusedB } = composable()`) and unreachable imports.
- For Playwright changes or UI flows covered by Playwright, install browsers if needed and run the relevant spec exactly as CI expects:
  - `cd projects/frontend && npx playwright install --with-deps chromium`
  - `cd projects/frontend && npx playwright test --project=chromium e2e/<relevant-spec>.ts`
- For onboarding/auth/routing changes, do not stop at a single happy-path spec. Run the broader Playwright surface that CI depends on (`npm run test:e2e`) or, if you are narrowing scope, explicitly include both onboarding and home/dashboard coverage so CTA and redirect regressions are caught before pushing.
- If you discover tests failing after your changes, root-cause them before assuming they are pre-existing. A test that was passing before your change and fails after is your responsibility.

## Lint quality gate
- **Always run `npm run lint` immediately after finishing code edits** and before `report_progress`. Do not defer lint to "final validation" — catch unused variables, missing imports, and type narrowing issues while edits are fresh.
- When destructuring a composable (e.g., `const { a, b, c } = useComposable()`), only destructure values you actually reference in the template or script. Unused destructured bindings produce ESLint `@typescript-eslint/no-unused-vars` errors that fail CI.
- When a composable handles its own cleanup internally via `onUnmounted`, callers do not need to destructure `stop*` / `cleanup*` functions unless they need to invoke cleanup manually before unmount.

## Unit test coverage requirements
- **All composables and `src/lib/` helpers with pure business logic must have unit tests.** Extract pure functions (time formatting, cost calculations, link-state logic) from Vue components into `src/lib/` or `src/composables/` so they can be tested without Vue or i18n context.
- Place composable unit tests in `src/composables/__tests__/` and lib unit tests in `src/lib/__tests__/`. Tests use Vitest with `environment: 'node'` — no browser APIs available.
- When you add a module with pure helpers, also add a `__tests__/<moduleName>.test.ts` covering: happy path, edge cases (zero, negative, empty), and format/boundary cases.
- The full unit test command is `cd projects/frontend && npm run test:unit`.

## PR description accuracy — preventing feature-claim / diff-only mismatch

**Before writing a PR description, always run `git diff FETCH_HEAD..HEAD --stat` (or `git diff origin/main..HEAD --stat` if that ref is available) to confirm what files are actually changed by this branch.** Write the PR description based only on what the diff shows, not on what is present in the repository as a whole (files that were already on main before the branch was cut must NOT be listed as "delivered" by this PR).

Root-cause of a past quality failure (March 2026, PR #24):
- The branch was cut from a main commit that already contained the full city-map implementation (CityMapView.vue, BuildingLot.cs, purchaseLot mutation, etc.) delivered in a previous session.
- The agent wrote a PR description claiming full feature delivery without verifying the actual diff vs main.
- The real diff only contained test additions; the PR description was misleading.

To prevent this from repeating:
1. Run `git diff FETCH_HEAD..HEAD --stat` at the start of every session to see what this branch actually contributes vs main.
2. If the diff is smaller than expected (e.g., implementation files are absent), investigate whether they were already merged to main in a previous PR.
3. Only claim features in the PR description that appear as **additions** in the diff.
4. If the implementation is already on main and the branch only adds tests or follow-up work, say so explicitly in the PR description.
5. Never let the presence of files in the working tree mislead you — files can already be on main.

## Empty-PR quality failure — the "initial plan only" anti-pattern

Root-cause of a past quality failure (March 2026, PR #46):
- The agent was assigned to implement the onboarding wizard. The implementation was already delivered on `main` in a prior session (by a different agent run) before this branch was cut.
- When the new agent session started, the diff was empty (only an "Initial plan" commit with no file changes). The agent responded by explaining the work was done — but never verified, fixed, or improved anything.
- The product owner reviewed the PR, saw no meaningful diff and no indication of quality improvements, and concluded the delivery was unfinished.

**When the diff is empty and the PR title implies work to be done:**
1. **Do not simply reply "it's already done."** Always investigate whether there are quality gaps, test coverage holes, or product-definition misalignments even when the core implementation exists.
2. Run the full test suite (`dotnet test` + `npm run test:unit` + `npx playwright test`) and fix any failures.
3. Check the product definition (PRODUCT-DEFINITION.md and ROADMAP.md and the linked issue) against the existing implementation and identify missing coverage.
4. Add missing backend tests (validation errors, duplicate prevention, all industry paths, unauthenticated calls).
5. Add missing E2E tests (skip-path, edge cases named in the issue acceptance criteria).
6. Update the copilot instructions with root-cause lessons so the failure does not repeat.
7. Only report completion after meaningful improvements are committed and all tests pass.

**Minimum quality bar for any PR that implements a user-facing feature:**
- Backend: validation error tests, unauthenticated tests, duplicate-prevention tests for every mutation.
- E2E: golden path + at least one interruption/resume test + at least one skip-path or error-recovery test.
- All tests must pass locally before pushing; never push with known failures.

## Power-grid follow-up quality — do not stop at roadmap/docs plus backend guardrails

Root-cause of a quality failure (May 2026, PR #345 / Power Plants & Energy System):
- The power-grid implementation was already on `main`, so the follow-up branch only added roadmap tracking plus a few backend guardrail tests.
- That was useful, but it was not enough proof for a large user-facing infrastructure feature whose PRODUCT-DEFINITION.md requirements also include visible weather/power-planning UX and authenticated API boundaries.
- The product owner correctly asked for better build/test proof, stronger PRODUCT-DEFINITION.md alignment, more coverage, and an explicit lesson so the same “already on main, minimal follow-up only” mistake does not repeat.

**Rules to prevent recurrence:**
1. **When a major feature is already on `main`, do not stop after adding roadmap text and a couple of backend tests.** Add at least one more coverage layer that proves the shipped user-visible behavior still matches PRODUCT-DEFINITION.md or ROADMAP.md (for example an active full-journey Playwright spec migrated out of archive).
2. **For authenticated GraphQL power/admin/economy surfaces, the minimum backend mutation/query coverage must include unauthenticated rejection in addition to validation and foreign-ownership checks.** A feature is not fully covered until anonymous access is proven blocked where required.
3. **If archived Playwright tests already cover the relevant PRODUCT-DEFINITION.md behavior, migrate the most important ones into `e2e/full-journey/**` instead of writing only backend tests.** Archived-only coverage does not protect default CI.
4. **Before replying to “fix build and tests,” run the real local pipelines from a clean dependency state** (`npm ci`, then `npm run lint`, `npm run test:unit`, `npm run build`, plus the relevant Playwright specs and backend Release tests). Do not assume prior-session installs still exist.
5. **For infrastructure/economy features with visible dashboards or planning panels, always include a fresh screenshot of the shipped UI in the reply.** Backend-only proof is not enough when the product requirement is partly visual.

## Frontend CI parity — avoid local/CI type-check drift

Root-cause of a quality failure (March 2026, PR #52 onboarding follow-up):
- `frontend-ci-cd` failed in CI with a `vue-tsc` error even though the agent had previously seen a local `npm run build` succeed.
- The missing type surface (`ProductType.imageUrl`) was still referenced by the app, but the local check did not expose it before the branch was pushed.

**When frontend CI reports a type-check failure but local build looked green:**
1. Pull the failing GitHub Actions job logs and identify the exact file/line before assuming the failure is transient.
2. Re-run the frontend pipeline from a clean dependency state (`npm ci`, then `npm run lint`, `npm run test:unit`, `npm run build`) so CI and local validation match.
3. If the failure is a missing property on a shared frontend GraphQL type, update the canonical type definition in `src/types/index.ts` and then rerun the affected build/tests.

## Frontend merge/rebase hygiene — prevent duplicate type members

Root-cause of a quality failure (March 2026, PR #52 after rebasing with `main`):
- A merge from `main` changed the shared frontend type surface and left `ProductType.imageUrl` declared twice in `src/types/index.ts`.
- ESLint stayed green, but `vue-tsc` in `frontend-ci-cd` correctly failed with `TS2300 Duplicate identifier`.

**When your branch is rebased or merged with `main`:**
1. Re-open `src/types/index.ts` (and any other shared type files touched by the merge) and scan for duplicated properties or merge leftovers before assuming the branch is still green.
2. Re-run the clean frontend pipeline (`npm ci`, `npm run lint`, `npm run test:unit`, `npm run build`) after the merge/rebase, even if the branch was green before.
3. Treat any new CI type-check failure after a merge/rebase as a real regression in the merged branch head and fix that head state directly.

## Frontend merge parity — main can advance between sessions

Root-cause of a recurring CI failure (March 2026, PRs #89):
- A new commit landed on `main` while the branch was in review (`0bd706a` added `src/lib/utils.ts` with `deepEqual(a: any, b: any)`). This violated the ESLint `@typescript-eslint/no-explicit-any` rule.
- The branch appeared locally clean but CI ran the PR against the HEAD of `main` and caught the violation.
- Fixing the lint error by replacing `any` with `unknown` then caused `vue-tsc` to fail because `unknown` does not support array indexing or string key access without explicit type narrowing.

**Correct fix for `unknown`-typed generic deep-equality functions:**
- Use `Array.isArray(a) && Array.isArray(b)` (both must be narrowed) before accessing array indices.
- Cast to `Record<string, unknown>` after confirming the type is a non-array object before accessing string keys.
- Never use `a[i]` or `a[key]` on a value typed as `unknown` — TypeScript will reject it at compile time even when ESLint passes.

**At the start of every session:**
1. Run `git fetch origin main:refs/remotes/origin/main && git merge refs/remotes/origin/main` before ANY local lint/build validation. Note: `git fetch origin main` then `git merge refs/remotes/origin/main` is the reliable two-step approach because `FETCH_HEAD` points to the fetched commit which may be the same as HEAD if the branch is already up-to-date.
2. Run `npm run build` (NOT `npm run build:ssr`) to exercise `vue-tsc` type checking. The `build:ssr` command only invokes Vite's SSR bundler and does NOT run `vue-tsc`, so TypeScript errors are missed. `npm run build` runs `type-check` (vue-tsc --build) AND `build-only` in parallel — both must pass.
3. Use `npm run build` as the canonical type-check step. The `build:client` command does NOT fail on type errors; only `npm run build` (which includes the `type-check` script) catches them.

**When a merge conflict occurs in `utils.ts` or shared utility files:**
- Both branches may have valid changes. If the logic is functionally equivalent, prefer the main version to minimize divergence.
- After resolving conflicts, `git add` the file and run `GIT_EDITOR=true git merge --continue` to complete the merge without opening an editor.
- Always re-run lint + `npm run build` + tests after any merge to confirm no regressions.

## Minimal-change PR quality — prove the gap, don't just fix the symptom

Root-cause of a quality failure (March 2026, PR #63 onboarding routing fix):
- The actual fix was correct (route "Get Started" to /onboarding instead of /login) and all tests passed.
- However, the PR did not include E2E tests that explicitly exercised the new routing path from the home page (starting at `/`, clicking "Get Started", landing on `/onboarding` as an unauthenticated guest).
- The product owner saw a minimal diff without proof of the guest journey working end-to-end, and concluded the implementation was incomplete.

**When fixing a single gap in a fully-implemented feature:**
1. **Always add a test that specifically exercises the fixed behavior.** If you route "Get Started" to `/onboarding`, add an E2E test that starts at `/`, clicks "Get Started", and verifies `/onboarding` is reached without auth.
2. **Add tests that prove the end-to-end user journey works from the entry point you changed.** The home page CTA test should continue through the onboarding wizard steps, not just assert the URL.
3. **Include at least one golden-path E2E test that covers the full flow affected by the fix.** For this routing fix: home → guest onboarding → register → empire launched.
4. **Explain in the PR description what the gap was and how the test proves it is fixed.** Link to the acceptance criterion it satisfies.
5. **Do not consider a routing-only fix "done" without E2E proof.** Routing changes are easy to regress; tests are the safety net.

## PR draft state and CI triggering — do not leave PRs in draft

Root-cause of a quality failure (March 2026, PR #76 guest onboarding):
- The PR was opened in draft state. Because it was draft, CI workflows did not trigger, so the product owner saw "no checks reported."
- The agent had passing tests locally but the PR description only reflected the initial plan with one small backend test addition — not the full completed scope.
- Product owner rejected the PR with: "no reported CI checks," "missing proof of completed implementation," "missing automated coverage."

**How to prevent this:**
1. **Never leave a PR in draft state when the implementation is complete.** A PR should be marked "ready for review" as part of delivery, not left for someone else to un-draft.
2. **Pushing a non-empty commit triggers CI.** If CI is not running, verify the branch has pushed commits. Every `report_progress` call pushes, so CI should trigger automatically after the first code commit.
3. **If CI fails with infrastructure errors (e.g., Docker registry "Username and password required"), that is not a code failure** — it is a secrets/credentials issue in the repository settings. Focus on fixing code failures; infrastructure credential failures are the repository owner's responsibility.
4. **The PR description must explicitly link to the issue it resolves** using GitHub's `Fixes #N` or `Closes #N` syntax so reviewers can trace the PR back to the product requirement.
5. **Always demonstrate the full scope of delivery in the PR description**, not just the last incremental change. Reviewers need to see what was already on main vs what this branch contributes — make both clear.
6. **Respond to product-owner review comments by adding concrete proof** (test names, passing counts, screenshots) — never by just asserting "it works."
7. **Before replying to a review comment that claims the PR is only an initial-plan/placeholder state, verify the current branch head commit and workflow statuses first.** If implementation commits already exist, reply with the exact short commit hash, concrete test evidence, and the screenshot link so stale review context does not lead to false "not implemented" conclusions.

## "Already on main" quality mandate — investigating before claiming done

Root-cause of a quality failure (March 2026, PR #93 initial session):
- The branch diff vs main was empty. The agent found the onboarding wizard already implemented and reported it as complete without investigating bugs or gaps.
- A silent supply chain bug (MaxPrice blocking Food Processing) and poor UX copy (1-sentence industry descriptions not matching ROADMAP) both went undetected.

**When the diff is empty and the feature appears "already implemented":**
1. Run the full supply chain end-to-end for **every variant** defined in the PRODUCT-DEFINITION.md and ROADMAP.md, not just the first happy path.
2. Compare every visible UI string against the PRODUCT-DEFINITION.md and ROADMAP.md content requirements for that screen. Short descriptions that don't explain fantasy/product/why are UX gaps.
3. Run `dotnet test` with a filter targeting the specific feature area to find failures the happy-path tests mask.
4. Screenshot every wizard step and compare against the PRODUCT-DEFINITION.md and ROADMAP.md description before declaring done.
5. A feature is only "done" when ALL of: CI passes, product copy matches PRODUCT-DEFINITION.md and ROADMAP.md, all industries work end-to-end, and tests cover every defined variant.

## CI infrastructure failures vs code failures — always distinguish before reporting

Root-cause of a quality failure (March 2026, PR #107):
- The product owner asked "Fix build and fix tests" after seeing `frontend-ci-cd` failures on `main`.
- The failures were Docker registry credential errors (`Username and password required` on `docker/login-action`) — a repository secrets/infrastructure issue, not a code failure.
- The agent had already confirmed all code tests pass (235 backend, 494 unit, 238 E2E) but did not explicitly distinguish infra failures from code failures in its reply, causing continued concern.

**Rules to prevent recurrence:**
1. **When CI is failing, always check the job logs first.** If the failure is in a Docker push/login step and says "Username and password required", it is an infrastructure credentials issue — not a code failure. Report it explicitly as such.
2. **Before claiming "CI passes", list exactly which workflows pass and which fail, and why each failure category is not a code regression.**
3. **Infrastructure CI failures (Docker credentials, registry unavailable, missing secrets) are the repository owner's responsibility.** Do NOT try to fix them by changing code. Report them clearly and proceed to address any code-level gaps.
4. **When a PR has a small diff (e.g., only regression tests), explicitly prove the broader implementation is working:** run all test suites locally, provide test counts, and include screenshots of the live UI flow.
5. **The "Addressing comment on PR" agent run always has CI triggered for the branch.** If the branch CI passes but `main` CI fails, that is a main-branch infrastructure issue and not related to the PR.

## Previous session quality failure — "already done" anti-pattern with no added value

Root-cause of a quality failure (April 2026, PR #151):
- The branch diff vs main was a single "Initial plan" commit with no code changes beyond cleanup.
- The agent verified all tests passed and declared the feature "already done" without investigating what improvements could still be made.
- This violated the "Empty-PR quality failure" and "already on main quality mandate" lessons documented above.
- The product owner's comment "increase test coverage" was a signal that the existing tests were insufficient — not that they were broken.

**When a PR comment says "increase test coverage":**
1. **Treat it as a concrete gap, not a vague ask.** Identify which variants, cities, industries, or edge cases are not covered, then add them.
2. **Run a gap analysis**: for each seeded entity (city, industry, product), check if there is a dedicated backend test AND a dedicated E2E test. If not, add them.
3. **Always add tests for the third option** (Vienna as the third city, Healthcare as the third industry, etc.) since tests tend to cover the first two and miss the third.
4. **Do not stop at confirming existing tests pass.** The ask is for more tests, not for confirmation that the current ones work.
5. **Commit the new tests before replying** — the reply should reference the commit hash and list what was specifically added.

## UI proof requirement — always include a screenshot when the feature has a visual component

Root-cause of a product owner rejection (April 2026, PR #266 building performance dashboard):
- The core building performance dashboard (backend query, GraphQL wiring, frontend chart component, refresh stability) was already implemented on `main`.
- The agent added meaningful test coverage (4 backend edge case tests, 5 unit tests, 3 E2E tests) and all suites passed.
- However, the PR was rejected as "not ready" because the agent never provided a screenshot of the working UI to prove the feature was visually functional.
- The product owner could not see from the PR description that the financial chart, summary metrics, and refresh-stable behavior existed in the live app.

**Rules to prevent recurrence:**
1. **When a PR implements or verifies any user-visible UI feature, ALWAYS take a Playwright screenshot and include it in the reply or PR description.** Use the `page.screenshot()` call in a dedicated E2E spec, capture the output, and attach it via the `view` tool.
2. **The correct screenshot method for CI environments:** write a temporary `e2e/screenshot-test.spec.ts`, run it with `CI=true npx playwright test --project=chromium e2e/screenshot-test.spec.ts`, then view the captured `.png` file with the `view` tool. Delete the temp spec before committing.
3. **A PR description that says "already implemented" without a screenshot is not sufficient proof** for a product owner who cannot run the app locally. Provide visual evidence.
4. **Hover the chart to show the per-tick tooltip in the screenshot** — this proves both the chart renders AND the interactivity works.
5. **When the diff is small (only tests), the reply comment must include**: (a) a screenshot of the working feature, (b) the exact test counts, (c) which acceptance criteria the tests verify.

## Alias/name validation contract changes — always update boundary tests and roadmap status in the same PR

Root-cause of a quality gap (May 2026, PR #313 alias onboarding):
- The display-name validation limit was tightened in API code from 100 to 40 characters to match the product requirement, but an existing backend boundary test (`UpdateDisplayName_Exactly100Chars_Succeeds`) was not updated.
- `api-ci-cd` failed in CI with one failing test while other workflows were green, creating a "work not finished in proper quality" review outcome.
- The onboarding roadmap section and checklist were also left stale after implementation, which made product-completion status look inconsistent.

**Rules to prevent recurrence:**
1. **When changing any validation bound (max length, min length, numeric range), update all matching boundary tests in the same commit.** For display-name length changes, this means both the "too long" test and the "exact boundary succeeds" test must be aligned immediately.
2. **Always inspect failing workflow logs before further coding and classify the exact failing test by name.** For this PR pattern: run `list_workflow_runs` → `list_workflow_jobs` → `get_job_logs`, then fix the named test first.
3. **For product-definition checklist items, update `ROADMAP.md` status in the same PR once functionality and tests are complete.** Do not leave completed onboarding items unchecked.
4. **After adding onboarding/profile alias behavior, minimum regression coverage must include:** valid update, duplicate rejection, unauthenticated rejection, too-long rejection, and "existing alias is preserved on shared-auth sign-in".

## CHANGELOG.csv growth — tests querying gameNewsFeed must use limit 500, not 100

Root-cause of a CI failure (April 2026, PR #weekly-reports):
- `GameNewsFeed_CsvImportedEntriesAreVisibleInFeed` used `limit = 100` in the GraphQL query.
- CHANGELOG.csv grew to 139+ rows. The query is ordered by `PublishedAtUtc DESC`, so the oldest entries fall outside the 100-item window.
- `changelogItems.FirstOrDefault(...)` returns `default(JsonElement)` (a struct) when the sought entry is not found. `Assert.NotNull(default(JsonElement))` silently passes because structs box to non-null objects. Then `bankCap.GetProperty("localizations")` throws `InvalidOperationException`.

**Rules to prevent recurrence:**
1. **When querying `gameNewsFeed` in tests that verify a specific CSV-imported entry, use `limit = 500`** (the max allowed) to ensure all entries are within the result window, regardless of how many rows CHANGELOG.csv has.
2. **Never use `Assert.NotNull` on a `JsonElement` value type.** Instead use `Any()` + `First()` pattern:
   ```csharp
   bool found = list.Any(item => /* predicate */);
   Assert.True(found, "Entry not found in feed.");
   var entry = list.First(item => /* predicate */);
   ```
3. **Every time CHANGELOG.csv grows beyond the previously assumed row count, check whether any test uses a hardcoded `limit` smaller than the current row count.** Keep the limit at 500 to future-proof against further growth.
4. **xUnit analyzer warning `xUnit2002: Do not use Assert.NotNull() on value type`** is a real bug signal, not just a style warning. Treat it as a required fix.

## PR hygiene after feature delivery — avoid unrelated regressions and temporary test leaks

Root-cause of a quality failure (May 2026, PR #315 follow-up):
- A temporary screenshot spec (`tmp-destroy-screenshot.spec.ts`) created for UI proof was accidentally committed.
- An unrelated Playwright file (`personal-name-generator.spec.ts`) was unintentionally modified while addressing the building-destroy issue.
- CI then failed on that unrelated test with `TypeError: regenerated.trim is not a function`, causing avoidable rework and review delay.

**Rules to prevent recurrence:**
1. **Before every `report_progress`, inspect the exact staged file list with `git --no-pager show --name-only --stat` (or `git status --short`) and confirm every file is in-scope for the issue.** Revert unrelated changes immediately.
2. **Temporary screenshot specs must never stay in the repository.** If you create a `tmp-*.spec.ts` to capture proof, delete it in the same session before committing.
3. **After touching any Playwright spec file, run that specific spec in CI mode before pushing.** If a changed file is unrelated to the issue scope, restore it instead of carrying it into the PR.
4. **When CI fails on a PR, first classify whether the failure is in-scope or unrelated drift.** Fix the failing test if in-scope; if unrelated and introduced accidentally, revert that file to keep the PR surgical.

## Weekly security audit recurrence prevention — authorization and fairness hardening

Root-cause of the 2026-W19 audit findings (`audits/2026-W19-security-audit.md`):
- Several economically sensitive read surfaces were left open by default because query methods were added without explicit `[Authorize]` decisions and without unauthenticated regression tests.
- Telemetry ingestion relied on shared registration secrets but lacked strict shard identity requirements, which weakened event attribution and moderation confidence.
- API keys effectively inherited full account power, so a leaked key had the same blast radius as a stolen primary session token.
- Some fairness-critical flows (FX execution windows, market concurrency, foreclosure transitions) relied on happy-path validation but lacked adversarial replay/race-condition coverage.
- Error responses in object-authorization boundaries sometimes exposed business detail useful for foreign-object enumeration.

Rules to prevent recurrence:
1. **Every new GraphQL query and mutation must declare explicit auth intent in code review:** either `[Authorize]` or documented public/service access rationale. "No attribute" must never be accidental.
2. **For every finance, shareholder, ranking, collateral, or admin surface, add the full boundary test triad:** unauthenticated rejection, foreign-owner rejection, and authorized-owner success.
3. **Apply deny-by-default for sensitive read APIs.** If endpoint content can provide competitive intelligence, require auth first and then narrow with ownership or role checks.
4. **Telemetry mutations that affect cross-server ranking must require both registration key and non-empty `serverKey`, and must validate that `serverKey` belongs to an active registered shard.**
5. **Any API key feature must be scope-bound.** Never ship "full-account" keys without explicit granular scopes and middleware enforcement.
6. **Any execution flow that uses quotes or market snapshots (FX, exchange, loan repricing) must include replay-resistant inputs** (issuedAt/expiry/nonce/idempotency key) and server-side freshness checks.
7. **Concurrency-sensitive economic mutations must enforce optimistic concurrency tokens at commit-time** and must include integration tests with simultaneous requests proving deterministic winner/loser outcomes.
8. **MasterApi and game Api token boundaries are privilege-critical.** Always validate issuer/audience separation and ensure impersonation detection compares actor vs effective identities, not just claim presence.
9. **Bot automation paths must never trust client-provided company or account identifiers alone.** Resolve ownership from authenticated principal and reject cross-owner operations on every mutation path.
10. **Object-level authorization failures should return minimally revealing messages** (for example "not found or not owned") while logging full internal context for administrators.
11. **Before closing any security PR, map each changed endpoint to OWASP API Top 10 categories** (API1 BOLA, API5 BFLA, API6 business-flow abuse, API10 unsafe integrations) and confirm at least one regression test per applicable category.
12. **Weekly audit follow-ups must produce implementation issues, not only narrative reports.** Every High/Critical finding must be linked to a roadmap task and a tracked test gap before the audit is marked complete.

## Security audit CI gate — `<!-- issue: #NNN -->` annotations are mandatory

Root-cause of a CI gate failure (May 2026, PR #391 security board):
- The `security-audit-board` workflow runs a `--gate` check on every PR to `main`.
- Seven High/Critical findings in `audits/2026-W19-security-audit.md` had no linked implementation issue, so the gate failed with exit code 1.
- Findings with status `In-Progress` still fail the gate unless they have a `<!-- issue: #NNN -->` annotation. The gate only exempts `Resolved` findings.
- The script logic: `status !== 'Resolved' && issues.length === 0` → gate fails.

**Rules to prevent recurrence:**
1. **When a new audit file is added (e.g., `audits/security-audit-YYYY-Www.md`), annotate every High/Critical finding's Status line with `<!-- issue: #NNN -->` before merging.** The annotation format is: `- **Status:** Open <!-- issue: #391 -->`.
2. **`In-Progress` is NOT sufficient to pass the gate.** Only `Resolved` bypasses the issue-link requirement. An `In-Progress` finding without an issue link will still fail CI.
3. **Use the relevant PR or issue number that tracks the fix implementation.** PR numbers and issue numbers share the same GitHub number pool, so both are valid.
4. **Multiple issues on one finding are supported:** `- **Status:** Open <!-- issues: #389, #391 -->`.
5. **When adding a new `audits/*.md` file, run `node .github/scripts/audit-board.mjs --gate` locally before committing** to verify the gate would pass. This is a zero-dependency Node.js script with no install required.
6. **The gate only checks the latest audit file** (lexicographically last `*.md` filename in `audits/`). Older audits with unlinked findings do NOT cause gate failures once a newer audit exists.

## Secret-scanning workflow CI failure — gitleaks PR scans require explicit token env

Root-cause of a quality failure (May 2026, PR #437 follow-up):
- A new `secret-scanning` workflow was added with `gitleaks/gitleaks-action@v2`, but the action was invoked without `GITHUB_TOKEN` in the step environment.
- On pull_request events, gitleaks action now hard-fails with: `GITHUB_TOKEN is now required to scan pull requests`.
- After adding `GITHUB_TOKEN`, the workflow still failed because `actions/checkout` used the default shallow clone (`fetch-depth: 1`) and gitleaks PR commit-range scan could not resolve the base commit range.
- After enabling full history, gitleaks still failed because a safe `.env.example` placeholder (`Jwt__SigningKey=...`) in an earlier commit was flagged in commit-range scan history, blocking the PR even though no real secret existed.
- Result: build/test request from product owner failed despite code tests being green.

**Rules to prevent recurrence:**
1. **Any workflow using `gitleaks/gitleaks-action` on pull_request MUST set `env: GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}` on the action step.** Do not assume implicit token propagation.
2. **When adding a new CI workflow, inspect the first run logs immediately and fix action-specific required inputs before declaring the PR ready.**
3. **For gitleaks PR scans, checkout must use full history (`actions/checkout` with `fetch-depth: 0`) so the base/head commit range exists.** Shallow checkout can fail with `fatal: ambiguous argument '<base>^..<head>'`.
4. **Keep gitleaks history scan enabled for PRs, but add a narrow `.gitleaks.toml` allowlist for known safe placeholders** (for example `Jwt__SigningKey` examples in `.env.example`). Do not disable git-history scanning as a general workaround.
5. **Use low-entropy human-readable placeholders in `.env.example`** (for example `set-via-secrets-manager`) to reduce generic-api-key false positives.
6. **When a reviewer says \"Fix build and fix tests\", always separate failing category by workflow logs first** (code tests vs workflow wiring) and fix all in-PR failures, including newly added workflow configuration errors.
7. **For security configuration hardening PRs, include unit coverage for new guard helpers** (for example connection-string and root-admin placeholder detection), not only host-startup tests.

## Merge-conflict completion quality — preserve both sides and remove duplicate roadmap drift

Root-cause of a quality gap (May 2026, PR #437 follow-up):
- The branch had unresolved `main` merge conflicts and could not be merged despite green checks on the previous head.
- Conflict resolution in `ROADMAP.md` initially preserved both sides but left a duplicate checklist item (`Move RootAdministratorEmails...`) with conflicting completion states.
- This made product-alignment proof ambiguous even though the implementation and tests were complete.

**Rules to prevent recurrence:**
1. **When product owner requests merge-conflict resolution, always unshallow/fetch `origin/main` first and merge/rebase immediately before claiming completion.**
2. **After resolving conflicts, scan edited roadmap/checklist files for duplicate items with opposite states (`[x]` and `[ ]`) and keep only the canonical current state.**
3. **For merge-fix sessions, re-check branch CI statuses on the new head SHA (not the previous head) before replying to review comments.**

## Company Settings follow-up quality gate — tabbed UI + GraphQL surface inventory coverage

Root-cause of CI failures (May 2026, PR #455 company settings/dividend governance):
- `CompanySettingsView` moved salary/administration sections behind tabs, but existing Playwright tests still asserted tab content without switching tabs first, so CI reported hidden locators.
- A new sensitive query (`companyAdministrationOverhead`) was added without the required GraphQL-surface coverage tests (`unauthenticated rejection` + `owner success`), so `graphql-surface-inventory` gate failed.

**Rules to prevent recurrence:**
1. **When moving existing content behind tabs (`v-show`/`v-if`), update all existing E2E tests to click the target tab before asserting tab-local elements.**
2. **For each newly added sensitive GraphQL operation, add the boundary tests required by `graphql-surface-inventory` in the same PR** (at minimum unauthenticated rejection and authorized owner success).
3. **When CI shows `graphql-surface-inventory` failure, inspect logs for the exact missing test contract string and implement those named tests before any additional refactoring.**

## CI result freshness gate — verify latest SHA, not stale failed checks

Root-cause of repeated review loops (May 2026, PR #499 follow-up):
- Build/test fixes were pushed on newer commits, but the visible failing Playwright check in PR history was still attached to an older SHA.
- This created repeated "fix build/tests" comments despite local/full-suite green verification on the latest branch head.

Rules to prevent recurrence:
1. **After pushing CI fixes, verify workflow status is attached to the latest branch head SHA before replying.** Do not rely on older failed checks in PR history.
2. **If the latest SHA has no run for a required workflow yet, trigger a fresh commit-scope validation signal (for example a minimal follow-up commit with additional test coverage) and then re-check statuses.**
3. **In comment replies, report both the fixing commit hash and which failing run belonged to an older SHA** so review context stays aligned with the actual branch head.

## Repeated review-loop quality gate — each follow-up must add net-new proof

Root-cause of repeated review loops (May 2026, PR #499 follow-up):
- Repeated "fix build/tests + increase test coverage" comments can recur when updates only restate prior fixes without adding new verifiable evidence on the latest head.

Rules to prevent recurrence:
1. **For each repeated follow-up comment, add at least one net-new automated assertion** (not a duplicate of an earlier test body) that strengthens the same feature contract.
2. **When replying, always reference the newest commit hash and latest-head CI context** so reviewers can distinguish stale failed runs from current branch state.
3. **When a latest-head workflow is still in progress, state that explicitly and separate it from older failed runs by SHA.** Do not present historical failed checks as unresolved current-head failures.
