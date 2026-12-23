# Web frontends (Vue)

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/frontend.md`) and read only the sections you need.

## Frontend pages
- **HomeView** (`/`): Hero section, game status cards (tick, tax rate, active players), leaderboard table. CTA changes based on auth state: "Get Started" (unauthenticated) → "Start Your Empire" (authenticated but onboarding not completed) → "Go to Dashboard" (onboarding completed).
- **LoginView** (`/login`): Login/Register toggle form with email, password, optional display name, plus Biatec OIDC sign-in redirect.
- **AuthCallbackView** (`/auth/callback`): OIDC callback handler that validates state/nonce, stores token session, and loads player profile.
- **OnboardingView** (`/onboarding`): guided city-first onboarding flow: choose city, choose industry, choose starter product, choose IPO plan, purchase the first factory lot, purchase the first sales shop lot, then save progress/complete. Generated company/person names are not editable in onboarding; preserve them in state for backend submission and guest migration. If onboarding is interrupted after the factory purchase, the player resumes directly into the shop step using backend-owned onboarding state.
- **DashboardView** (`/dashboard`): Player info, company cards with buildings list, empty state with link to onboarding.
- **ManufacturingEncyclopediaView** (`/encyclopedia` and `/encyclopedia/:topicSlug`): The encyclopedia opens with a top topic menu and supports routed topics `onboarding-help`, `factory-layout-help`, and `resources-definition`. Onboarding help includes six step screenshots (industry, product, city, IPO, factory lot, shop lot) with deeper localized explanations; factory layout help and resources definition content remain separately selectable from the top menu.
- **NewsView** (`/news`): Shared newspaper and changelog feed rendered from MasterApi-backed entries. Opening the feed marks published entries as read for the authenticated player and clears the unread navbar badge.
- **GameAdminDashboardView** (`/admin`): Admin-only operations dashboard for money-inflow signals, multi-account heuristics, impersonation, invisible-chat mode, local/global admin management, and multilingual news/changelog publishing.

## Internationalization (i18n)
- Frontend uses vue-i18n v11 in Composition API mode (`useI18n()` with `t()` and `locale.value`).
- Locale files: `src/i18n/locales/{en,sk,de}.ts`. Detection chain: localStorage (`app_locale`) → `navigator.languages` → `'en'`.
- All user-visible strings use `t()` calls with keys organized by feature: `common.*`, `nav.*`, `home.*`, `auth.*`, `onboarding.*`, `dashboard.*`.
- Master-frontend uses the same `en/sk/de` locale structure under `projects/master-frontend/src/i18n/locales/{en,sk,de}.ts` and persists language selection via localStorage key `master_locale`.
- For master-frontend changes, every new user-facing string must be added in all 3 locales (`en`, `sk`, `de`) in the same change. Do not leave fallback English literals in Vue templates or script error paths.
- When helper functions return UI labels (for example subscription labels), pass the `t` translator callback into the helper instead of hardcoding strings outside locale files.
- **vue-i18n v11 JIT compiler special characters**: The following characters are SPECIAL in vue-i18n message strings and must be escaped with `{'char'}` syntax when used as literal text:
  - `{` and `}` — used for interpolation; a bare `}` causes `SyntaxError: 10` (UNEXPECTED_CLOSE_BRACE / Invalid linked format)
  - `@` — begins a linked message reference (`@:key`); an email address like `user@example.com` MUST be written as `user{'@'}example.com`
  - `|` — used for plural rules
  - `$` — historical: `${param}` was NEVER valid vue-i18n syntax (use `{param}` instead); the `$` prefix is only added in the template caller, not in the message
- **Always validate locale files with the `@intlify/message-compiler` parser after adding or editing messages.** The SyntaxError fires at runtime (JIT) not at build time, and silently causes the entire component to render as `<!---->` in Vue 3's error boundary — making root-cause diagnosis very difficult.

## PWA and service-worker development
- `vite-plugin-pwa` is configured in `injectManifest` mode with custom service worker at `src/sw.ts`.
- Playwright's config sets `serviceWorkers: 'block'` globally so no SW installs during tests.

## Frontend component refactoring quality gate

When splitting a large Vue component or view into smaller pieces, you must preserve all original functionality. The following patterns are prone to silent regressions and must be verified before pushing:

### URL query param handling
- **When splitting a view component, audit for `route.query.*` reads.** If the original view reads `route.query.xxx` to pre-populate a form or select a tab, that logic must be carried into the child component that owns the relevant state. Losing the URL query param read silently breaks deep-link navigation.
- After splitting, verify each URL-based entry point documented in Playwright specs still works end-to-end.

### Reactive state lifetime and v-if
- **Do not use `v-if="loading"` / `v-else` patterns on parent components that would unmount children holding transient reactive state.** When a loading flag causes a child component to unmount and remount (via `v-if/v-else`), local `ref()` state inside that child (such as a swap result banner) is silently reset.
- If a parent needs to refresh its data after a child action (e.g., after a form submit), use a "silent reload" path that does NOT set `loading = true` — only toggle loading for the initial page load, not for background refreshes triggered by child events.
- Pattern: keep two reload functions in composables: `loadData()` (sets `loading = true`, for initial load) and `reloadSilently()` (refreshes data without toggling the loading flag, for post-action refreshes).

### Lint check per extracted file
- **Run `npm run lint` after extracting each new component file**, not only at the end of all extractions. Unused `const props = defineProps()` assignments (when `props` is never referenced), unused `useI18n()` destructures, and unused function parameters fail CI with `no-unused-vars` errors.
- The ESLint rule `@typescript-eslint/no-unused-vars` flags destructured variables even when they are not used. Only destructure what you use.
- The `@vue/eslint-config-typescript` does not configure `argsIgnorePattern: '^_'`, so even `_`-prefixed function parameters are flagged unless suppressed with `// eslint-disable-next-line`.

### E2E test run after each feature refactoring
- **After refactoring any view with Playwright specs, run the relevant spec before reporting completion:**
  ```bash
  cd projects/frontend
  npx playwright test --project=chromium e2e/full-journey/<feature>/<spec>.ts
  ```
- Do not defer E2E validation to the end of all refactoring work. Run specs per feature as you go so failures are small and easy to root-cause.

## Tick countdown and pending actions conventions
- `useGameStateStore` (`src/stores/gameState.ts`) is the single source of truth for authoritative simulation time on the frontend. It is started in `App.vue`, polls around the next tick boundary, and exposes `currentTick`, `currentGameYear`, `currentGameTimeUtc`, `nextTaxTick`, `nextTaxGameTimeUtc`, and `nextTaxGameYear`.
- Current in-game time in the navbar must come from the shared game-state store via `formatInGameTime()` from `src/lib/gameTime.ts`. Do not add separate page-local game-clock timers.
- Any view that shows tick-sensitive simulation data must use `useTickRefresh` (`src/composables/useTickRefresh.ts`) to refetch its page-specific data when the authoritative tick changes. This includes dashboards, leaderboards, live building views, onboarding completion state, and ledger/tax summaries.
- When refreshing a view on tick changes, preserve unsaved local draft state if the page supports editing. Do not wipe pending building-layout edits or similar client-side work-in-progress just because the authoritative tick advanced.
- `useTickCountdown` composable (`src/composables/useTickCountdown.ts`) is the single source of truth for next-tick countdown display. Do not inline countdown logic in views.
- `computeCountdownTimeStr(remainingMs)` is an exported pure helper from `useTickCountdown.ts` — use it when you need the raw time string, and test it in `src/composables/__tests__/useTickCountdown.test.ts`.
- `PendingActionsTimeline` component (`src/components/dashboard/PendingActionsTimeline.vue`) renders the player's scheduled building upgrades. It accepts `pendingActions: ScheduledActionSummary[]` and `loading: boolean` props.
- `DashboardView` uses the shared `useGameStateStore` for the tick clock and in-game time, and refetches dashboard-specific data (`myCompanies`, `myPendingActions`) on tick changes.
- Backend `myPendingActions` query (authenticated) returns `ScheduledActionSummary[]` ordered by `appliesAtTick` asc. Fields: `id`, `actionType`, `buildingId`, `buildingName`, `buildingType`, `submittedAtUtc`, `submittedAtTick`, `appliesAtTick`, `ticksRemaining`, `totalTicksRequired`.
- When testing `myPendingActions` in E2E, set `state.pendingActions` in the mock-api helper before `page.goto()`.
- Ledger summaries are tax-year scoped. Use `companyLedger(companyId, gameYear?)` for the selected year, show `history` for prior years, and keep `ledgerDrillDown(companyId, category, gameYear?)` aligned to the same selected year. The current year resets at the annual tax boundary, but historical years remain browsable in the ledger history UI.

## City map conventions
- `CityMapView.vue` lives at route `/city/:id`. It uses the `leaflet` package with OpenStreetMap tiles and `L.divIcon` for color-coded lot markers (green = available, blue = yours, gray = other owner).
- `BuildingLot` entity (`projects/Api/Data/Entities/BuildingLot.cs`) stores purchasable locations with `Latitude`, `Longitude`, `District`, `Price`, `BasePrice`, and comma-separated `SuitableTypes`. Also has `ResourceTypeId`, `MaterialQuality`, `MaterialQuantity` for raw material deposits. 14 lots are seeded for Bratislava in `AppDbInitializer.cs`.
- GraphQL: `cityLots(cityId)` is a **public query** (no auth required) so unauthenticated visitors can browse. `lot(id)` is also public. `purchaseLot` mutation requires auth and uses optimistic concurrency via `ConcurrencyToken`.
- A building placed via `purchaseLot` inherits the lot's `Latitude`/`Longitude` exactly.
- All city map UI strings use the `cityMap.*` i18n namespace, with district names under `cityMap.districts.*`. All three locales (en/sk/de) must have these keys.
- `makeDefaultBuildingLots()` factory in `e2e/helpers/mock-api.ts` provides 5 mock lots for E2E tests: 1 premium mine/factory lot (`Industrial Plot A1`), 1 affordable factory-only starter lot (`Factory Site B1`), 1 commercial lot, 1 residential lot, and 1 business lot. Use `state.buildingLots` to customize lot ownership in tests.
- When adding new city map E2E tests, always include `city-map.spec.ts` in the run; it is the canonical spec for the `/city/:id` route.
- Bratislava coordinates (for validation): lat 47.8–48.4°N, lon 16.8–17.5°E.
- The lot detail panel shows both `appraisedValue` (basePrice) and `price` (asking price) separately. When a lot has a raw material deposit and `price > basePrice`, a "resource premium" badge is shown next to the asking price. This implements the PRODUCT-DEFINITION.md and ROADMAP.md requirement: "The price to purchase the land includes also the base price for the raw material."
- A PR titled `[WIP]` must not be left in that state. Drive every PR to a production-ready, fully-tested state before reporting complete.
- Always confirm CI would pass by running the full local validation pipeline (backend Release build + tests, frontend lint + unit tests + build, full Playwright suite) before reporting completion.
- Remove `[WIP]` from the PR title when all acceptance criteria are met, all tests pass, and the code has been reviewed.

## Context-aware picker quality — rerun the full affected spec and respect `noUncheckedIndexedAccess`

Root-cause of a quality failure (April 2026, PR #336 / public sales product picker):
- A follow-up refactor changed the sales-picker BFS queue from `shift()` to indexed access (`const current = queue[readIndex]`) but did not narrow or assert the indexed value. `frontend-ci-cd` correctly failed with `TS18048: 'current' is possibly 'undefined'` under the repository's strict TypeScript settings.
- The new public-sales picker correctly filtered options to connected upstream products or current stock, but several older `building-detail.spec.ts` tests still assumed a starter shop could open the `PUBLIC_SALES` picker and see any product without first configuring the upstream `PURCHASE` unit.
- Only the new targeted picker tests were rerun before pushing. The full `building-detail` Playwright spec later exposed the stale assumptions in price-validation and generic picker UX tests.

**Rules to prevent recurrence:**
1. **After changing any context-aware picker/filtering rule, rerun the full affected spec file, not just the new tests.** For public-sales picker changes this means at least `CI=true npx playwright test --project=chromium e2e/building-detail.spec.ts`.
2. **When a `PUBLIC_SALES` picker test expects a product to be selectable in a starter shop, configure the upstream `PURCHASE` unit first unless the test is explicitly validating the empty state.** The context-aware picker is correct to hide unrelated products otherwise.
3. **For connectivity-aware selectors, add coverage for all three states:** connected-only, stock-preserved-only, and mixed connected-plus-stocked. Do not stop at a single happy path.
4. **With `noUncheckedIndexedAccess`, `const current = arr[index]` is nullable even inside a guarded loop.** Narrow it explicitly (`if (!current) break`) or use a justified non-null assertion after the loop condition proves the index is valid.

## Leaderboard / multi-query UI resilience — do not blank a healthy tab

Root-cause of a quality gap (April 2026, PR #239 / leaderboard split):
- `LeaderboardView` requested `rankings` and `companyRankings` in one combined GraphQL query.
- If `companyRankings` failed (for example due to backend/schema mismatch or mocked API drift), the whole page fell into a global error state and even the working player-rankings tab showed "Failed to fetch".
- Existing E2E coverage only exercised the player tab happy path, so the company tab and partial-failure behavior were not proven.

**Rules to prevent recurrence:**
1. **When a page has multiple independently-usable tabs backed by different GraphQL fields, fetch them independently.** A failure in one tab must not blank the content of another healthy tab.
2. **Do not use a single page-level error/loading state for independent tab datasets.** Keep per-tab loading/error state so the active working tab can still render.
3. **When adding a new GraphQL field to a page that already works, add E2E coverage for both the new happy path and a partial-failure fallback.** For leaderboard, that means proving the companies tab renders and proving players still render when `companyRankings` fails.
4. **Update the shared mock API helper for every new query field used by shipped UI.** Do not rely on partial mock payloads when the real page depends on the new field.

## Guest onboarding temporary-state guarantee — clearProgress after migration

Root-cause of a bug (March 2026, PR #76 guest onboarding follow-up):
- `saveGuestProgress()` called `finishOnboarding` successfully, set `completionResult.value`, and showed the authenticated completion screen.
- But no `clearProgress()` was called after the successful migration, so the reactive `saveProgress()` watch re-wrote the stale guest choices (step=5, lots, industry, city, etc.) back into localStorage.
- A test asserting `localStorage.getItem('onboarding_progress') === null` after migration correctly caught this bug.

**Rule: always call `clearProgress()` after a successful guest-to-authenticated migration** so the localStorage sandbox state is cleaned up. The watch-based `saveProgress()` will still fire on reactive updates, but the key insight is that after `clearProgress()` the authenticated code path will NOT re-write guest state because `isGuestMode` becomes false (the player is now authenticated).

## TypeScript build — always use `npm run build` not `npm run build:ssr` for type checking

Root-cause of a CI failure (March 2026, PR #115 global exchange):
- `GlobalExchangeView.vue` had `cities[0].id` on a `City[]` array — TypeScript's `noUncheckedIndexedAccess` or strict mode flags this as `Object is possibly 'undefined'` even when preceded by a `.length > 0` check.
- The agent ran `npm run build:ssr` locally and saw it pass. `build:ssr` only invokes Vite SSR bundling — it does NOT run `vue-tsc`. The TypeScript error was only caught by `vue-tsc --build` which runs as `type-check` inside `npm run build`.
- `frontend-ci-cd` failed with: `error TS2532: Object is possibly 'undefined'`.

**Rules to prevent recurrence:**
1. **Always use `npm run build` as the canonical local type-check step.** Never rely on `build:ssr` or `build:client` alone — neither runs `vue-tsc`.
2. **When accessing an array by index (`arr[0]`), always narrow to a variable first:** `const first = arr[0]; if (first) { ... }`. TypeScript strict mode does not consider `.length > 0` sufficient to narrow array subscript access.
3. **The correct CI-equivalent command is: `cd projects/frontend && npm ci && npm run lint && npm run test:unit && npm run build`** — where `npm run build` bundles BOTH type-check and build-only together. All three must exit 0 before pushing.

## Ledger page quality — prevent flickering on tick updates

Root-cause of flickering (current issue):
- `useTickRefresh` calls `fetchLedger()` which sets `loading.value = true`, causing the loading spinner to appear briefly on every tick update, leading to app flickering.
- The loading state is intended for initial load, not for background refreshes.

**Rules to prevent recurrence:**
1. **When using `useTickRefresh`, modify fetch functions to accept an `isRefresh` parameter.** Set `loading` only when `!isRefresh`.
2. **Call fetch functions with `isRefresh: true` in `useTickRefresh` callbacks** to avoid showing loading states during automatic refreshes.
3. **Ensure ledger data is tax-year scoped and drill-downs align with the selected year.** Use `ledgerDrillDown(companyId, category, gameYear?)` with the same `gameYear` as the ledger query.
4. **Add drill-downs for all major statement items as per PRODUCT-DEFINITION.md and ROADMAP.md:** revenue (sales items), costs (purchases, labor, energy, marketing), assets (building list), etc.
5. **For ledger improvements, always verify against PRODUCT-DEFINITION.md and ROADMAP.md requirements:** income statement, cash flow, balance sheet, drillable details, tax info, history.

## BankAccountSelector and mobile nav — always support all tradeable currencies and overflow scroll

Root-cause of CI failures (April 2026, PR #114 bank statement review):
- `BankAccountSelector.vue` was integrated into `ForexExchangeView` but it only rendered `<option>` entries for currencies in the player's `balances` list. The player doesn't have a CZK balance before their first swap, so `selectOption('CZK')` found 0 matching options and timed out.
- Additionally, the `AppHeader` mobile nav gained a new `Bank Statement` entry. With 14 nav items each ~50px tall, the Chat button was pushed below the 812px mobile viewport. All E2E tests clicking `getByRole('button', { name: 'Chat' })` after opening the mobile menu failed with "element is outside of the viewport".

**Rules to prevent recurrence:**
1. **When adding a `BankAccountSelector` or any currency/account `<select>`, ensure it always renders options for all available tradeable currencies.** For a "You receive" or "You send" selector backed by exchange rates, compute `toBalances` as a merged list: for every currency in `availableCurrencies`, include the player's actual balance if they have it, or `{ currencyCode, currencySymbol, balance: 0 }` otherwise. Never render only currencies the player currently holds.
2. **After integrating `BankAccountSelector` into an existing flow (like Forex swap), re-run all existing E2E tests for that flow before pushing.** The `forex-exchange.spec.ts` tests use `selectOption('CZK')` — verify those still work after any component change to the currency selector.
3. **When a new nav item is added to `AppHeader`, check whether the mobile nav still fits in the 375×812 viewport used by E2E tests.** The mobile nav must have `max-height: calc(100vh - 64px); overflow-y: auto;` so it scrolls instead of overflowing. Add this CSS defensively at first rather than only after it breaks.
4. **After adding a nav item, always run `chat-navigation.spec.ts` mobile tests locally** to confirm the Chat button is still reachable.

## Tailwind layout spacing — the global reset removes semantic margins

Root-cause of a design regression (April 2026, Home/Login/Forex spacing after Tailwind migration):
- `projects/frontend/src/assets/styles/main.css` resets all elements with `margin: 0` and `padding: 0`.
- Migrated views still depended on leftover element-level margins or removed scoped CSS spacing, so stacked sections visually collapsed and cards looked glued together.
- `HomeView.vue`, `LoginView.vue`, and `ForexExchangeView.vue` needed their page rhythm rebuilt from parent-owned Tailwind layout utilities instead of ad hoc CSS spacing.

**Rules to prevent recurrence:**
1. **When migrating a page to Tailwind in this repository, assume every semantic element has zero default spacing.** Recreate vertical rhythm explicitly with parent-owned `flex flex-col gap-*`, `grid gap-*`, `space-y-*`, and section `py-*` utilities.
2. **Prefer structural Tailwind spacing on the parent wrapper over scattered child `mt-*` / `mb-*` utilities or custom CSS margins.** Use child margins only for true one-off exceptions.
3. **For stacked cards or panels, make both layers explicit:** sibling sections need a parent `gap-*` / `space-y-*`, and each card needs its own `rounded-* border border-divider bg-card p-*` container.
4. **If a Tailwind migration removes a scoped CSS spacing rule, replace that spacing in the template in the same commit.** Do not rely on browser default margins because the global reset removes them.
5. **After migrating any landing, auth, or finance page, run the narrow page-level validation that can catch visual collapse** (`npm run lint`, `npm run build`, and the targeted Playwright spec for that page when one exists).

## Frontend spacing system — follow the shared design pattern document

Root-cause of repeated visual regressions (April 2026, landing/auth/forex spacing review):
- The frontend had Tailwind tokens and a global reset, but no shared page-shell or table-spacing contract.
- Each migrated view guessed its own `pt-*`, `gap-*`, and table gutter values, so pages repeatedly shipped with missing top clearance, weak section rhythm, and cramped table headers.
- The fix is now documented in `projects/frontend/docs/design-patterns.md`, which defines the default 8px spacing rhythm, page shell, hero, card, and data-table patterns.

**Rules to prevent recurrence:**
1. **For any new or migrated frontend page, read and follow `projects/frontend/docs/design-patterns.md` first.** Treat it as the default contract for page shells, cards, heroes, forms, and tables.
2. **Use the 8px spacing rhythm consistently.** Default to Tailwind values that map cleanly to the scale: `gap-2/3/4/6/8/10/12`, `px-4/6/8`, `py-4/5/6/8/10/12/16/20`.

3. **Every page under the sticky header must create explicit top breathing room.** The default page shell is `pt-6 lg:pt-8` with `pb-16 lg:pb-20` and an inner stack of `gap-10 lg:gap-12`.
4. **Let the parent own layout rhythm.** Do not rebuild page spacing with scattered child `mb-*` and `mt-*` utilities when a parent `gap-*` or section shell can express the structure more clearly.
5. **Primary data tables must live inside a table shell with wide gutters.** Default primary-table header/cell spacing is `px-8 py-5`; the first column must never visually touch the card edge.
6. **Hero and lead sections must be visually separated blocks.** They must not touch the header or the next section; use a dedicated shell, larger vertical padding, and clear CTA spacing.
7. **When a UI looks technically correct but still feels cramped, make an optical adjustment within the spacing scale instead of inventing arbitrary values.** Increase section separation before increasing tiny internal padding.

## Number-input v-models in Vue forms — never assume `.trim()` is safe

Root-cause of a Playwright failure (April 2026, building bank-account funding follow-up):
- `BuildingBankAccountPanel.vue` used `<input type="number" v-model="fundAmount">` and later assumed `fundAmount.value` was always a string by calling `.trim()`.
- In the production-built browser flow, the number input model could be a numeric value, so clicking **Transfer** threw `TypeError: ...trim is not a function` before the GraphQL mutation was sent.
- The E2E test first looked like a mock-route or selector problem because the button was visible and active, but a temporary debug spec exposed the runtime error and showed the success flow worked once the input was normalized safely.

**Rules to prevent recurrence:**
1. **For any Vue `v-model` bound to `<input type="number">`, type the ref as `string | number` (or normalize immediately) and never call string-only methods like `.trim()` without a type check.**
2. **Normalize numeric form values with `typeof value === 'number' ? String(value) : value.trim()` before validation/parsing.**
3. **When a Playwright form-submit test shows a visible enabled button but no network request is sent, check for `pageerror` / browser console runtime errors before blaming selectors or mock routes.**
4. **Prefer stable E2E assertions on the panel-scoped control and visible post-submit outcome** (for example a success status inside the funding panel) instead of relying on unscoped repeated button labels elsewhere on the page.

## Vue scoped-style extraction — never leave child visuals in a parent `<style scoped>` block

Root-cause of a design regression (April 2026, commit `e98acf480601054f251cb66c22441777e1063d82` / building-detail Tailwind migration):
- `BuildingDetailView.vue` was split into child components including `BuildingUnitGrid.vue`.
- The grid markup moved into the new child component, but the selectors that defined the grid card visuals (`.grid-container`, `.grid-header`, `.grid-cell`, `.link-toggle`, `.cell-item-block`, `.legend-item`, etc.) stayed behind in `BuildingDetailView.vue`'s `<style scoped>` block.
- Vue scopes parent and child SFC styles with different `data-v-*` attributes, so the parent-scoped rules no longer matched the extracted child DOM. The grid still rendered semantically, but borders, padding, connector styling, and tile layout disappeared.

**Rules to prevent recurrence:**
1. **When extracting markup from a Vue SFC that uses `<style scoped>`, move every matching selector into the new child component in the same commit.** Parent-scoped CSS does not automatically style extracted child DOM.
2. **If the extracted child would exceed the 500-line file budget, use one or more co-located stylesheets owned by the child** (for example `<style scoped src="./BuildingUnitGrid.layout.css"></style>`) instead of leaving child-specific selectors in the parent.
3. **After any Vue component extraction, grep both the new child template classes and the old parent stylesheet.** If classes like `.grid-cell` or `.link-toggle` still only have definitions in the parent after the markup moved, treat that as a blocker before pushing.
4. **Validate extracted visual components with the narrowest relevant Playwright spec or failure artifact, not just build/lint.** Scoped-style regressions still produce valid DOM snapshots and can slip past compile-time checks while the design is visibly broken.

## Multi-line inline Vue event handlers — always use semicolons or arrow functions

Root-cause of CI build failures (April 2026, PR #128 — after merging main):
- `ForexExchangeView.vue` had `@input="\n  quote = null\n  showConfirm = false\n"` — two statements separated by a newline with no semicolon.
- `BankManagementView.vue` had the same pattern in two `@click` handlers.
- Vite/Rollup's JavaScript parser treats the newline as an implicit statement terminator within the attribute value and then fails with `Error parsing JavaScript expression: Unexpected token, expected ","` at the second statement's position.
- These views built fine in older Vite versions but broke after Vite was upgraded; the pattern was always non-standard.

**Rules to prevent recurrence:**
1. **Never write multi-statement inline event handlers with bare newlines as separators.** Vue attribute values are parsed as JavaScript expressions; newlines are NOT statement terminators inside an attribute string.
2. **For two or more statements in an inline handler, use semicolons:** `@input="quote = null; showConfirm = false"`.
3. **For three or more statements, use an arrow function:** `@click="() => { a = 1; b = 2; c = 3 }"`.
4. **After any merge that brings in new Vue files from `main`, grep for the pattern** `grep -rn '@[a-z]*="$' src/ --include='*.vue'` and verify every match is either an arrow-function body (`() => {`) or a single statement. Multi-line multi-statement handlers without semicolons must be fixed before committing.
5. **Add dark-mode regression E2E tests for every view whose build syntax is fixed.** If a view was broken and is now fixed, prove it renders correctly in both themes with at least two Playwright assertions (dark background token + heading visible).

## Building edit tab regressions — preserve draft setup and no-unit edit surfaces

Root-cause of CI failures (May 2026, PR #491 follow-up):
- `applyStarterLayout` and `applyShopStarterLayout` populated draft units and then called `startEditing()`. Since `startEditing()` reloaded draft units from the current building state, starter units were immediately discarded and `Store Upgrade` stayed disabled.
- The maintenance tab redesign removed several legacy DOM hooks (`.unit-upgrade-staged-badge`, `.form-error`, `.current-level`, `.next-level`, and upgrade-impact ARIA labels), breaking existing full-journey tests.
- Moving Energy Settings into edit-only flow unintentionally hid it when no unit was selected; deep-link `/building/:id/edit/config` must still show energy controls.

Rules to prevent recurrence:
1. **When calling `startEditing()` from starter-layout helpers, call it BEFORE writing starter draft units** (or provide a no-reset mode). Never populate draft first and then invoke `startEditing()`.
2. **When redesigning upgrade/maintenance UI with Tailwind, keep existing E2E hook classes and ARIA labels** unless all dependent tests are updated in the same PR.
3. **Energy Settings moved to edit mode must remain accessible in the no-unit-selected edit state** (overview sidebar) in addition to unit-config context.
4. **If Upgrade Now introduces a confirmation dialog, update affected E2E tests to click Confirm** before asserting backend error/success messages.
