# Playwright E2E testing

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/e2e-testing.md`) and read only the sections you need.

## Playwright E2E testing

### Structure
- Tests live in `projects/frontend/e2e/`.
- Shared API mock helpers are in `e2e/helpers/mock-api.ts`.
- Test folders are organized as:
  - `e2e/full-journey/<category>/` — canonical CI suite and default local suite.
  - `e2e/docs/<category>/` — screenshot/documentation specs only.
  - `e2e/archive/<category>/` — archived or narrower regression specs not run by default.
- Default `npm run test:e2e` and CI must execute only `e2e/full-journey/**`.
- Screenshot specs are stored under `e2e/docs/` and are opt-in.
- Archived specs stay runnable with dedicated commands but are excluded from default runs.

### Always use the shared mock helper
All tests must set up API mocks **before** calling `page.goto()`. Use `setupMockApi(page, initialState)` from `./helpers/mock-api` to intercept all GraphQL API requests.

```ts
import { setupMockApi, makePlayer } from './helpers/mock-api'

test('shows dashboard', async ({ page }) => {
  const player = makePlayer()
  const state = setupMockApi(page, { players: [player] })
  state.currentUserId = player.id
  state.currentToken = `token-${player.id}`
  await page.addInitScript((token) => {
    localStorage.setItem('auth_token', token)
    localStorage.setItem('auth_expires', new Date(Date.now() + 7200000).toISOString())
  }, `token-${player.id}`)
  await page.goto('/dashboard')
})
```

### Mock API types and factories
- `MockPlayer`, `MockCompany`, `MockBuilding`, `MockBuildingUnit`, `MockCity`, `MockResourceType`, `MockProductType`
- Factory functions: `makePlayer()`, `makeAdminPlayer()`, `makeDefaultCities()`, `makeDefaultResources()`, `makeDefaultProducts()`, `makeChairProduct()`, `makeBratislava()`
- Authentication helper: `loginAs(page, state, player)` — fills login form with English labels

### Authenticated test pattern
For tests that need authentication:
1. Create a player with `makePlayer()`
2. Pass it in `setupMockApi(page, { players: [player] })`
3. Set `state.currentUserId` and `state.currentToken`
4. Use `page.addInitScript()` to set localStorage before page load
5. Navigate with `page.goto()`

### Bank-account + account-context E2E rules
- For buy-building, bank-capital, loan settlement, and destination-currency affordability tests, seed `state.myBankAccounts` for the active company. Do not rely on legacy `company.cash` or `playerCurrencyBalances` when the shipped UI reads company bank-account balances.
- Account-management surfaces (`/bank-statement`, the loan marketplace Accounts tab, and the building bank-account panel) must not hide the only seeded account because of navbar city context. If the scenario is city-specific, include `cityId` in the mocked bank account; if the page is account-centric, prefer assertions that do not depend on city filtering.
- When you seed `state.myBankAccounts`, include realistic metadata such as `ownerType`, `ownerDisplayName`, and `cityId` where relevant. Missing metadata can silently filter a valid fixture out of the rendered UI.
- When `/buy-building/:companyId?type=BANK` pre-selects the bank type, assert the resulting bank setup UI (capital guidance, rate inputs), not a still-visible type card. That step is intentionally skipped by the query-param flow.
- The navbar account switcher trigger is the active account button itself (`.account-trigger` / current account name), not a generic “Switch account” button. Update E2E selectors accordingly.

### Selectors – prefer accessible locators
Use Playwright's accessible locators in this order of preference:
1. `page.getByRole('button', { name: '…' })` — preferred for interactive elements
2. `page.getByLabel('…')` — preferred for form fields
3. `page.getByRole('heading', { name: '…' })` — preferred for headings
4. `page.locator('.css-class', { hasText: '…' })` — acceptable for component-level checks

**Strict mode**: Playwright runs in strict mode by default. When text can match multiple elements, scope with a container: `page.locator('.company-card').first().getByRole('heading', { name: '…' })`.

### Assertions
- Always `await expect(...)` — never use bare `expect()` in async tests.
- Use `toBeVisible()` to confirm rendered UI, `toContainText()` for partial text.
- Avoid fixed `page.waitForTimeout()` calls; rely on `expect(...).toBeVisible()` or `page.waitForURL()`.

### CI
- Playwright tests run via `.github/workflows/playwright.yml`.
- Only Chromium is used in CI. Run all browsers locally if needed.
- The CI workflow builds the client first then runs `npm run test:e2e:full-journey -- --project=chromium`.
- If you change onboarding, auth routing, home CTA behavior, or dashboard redirect/resume behavior, run the broader affected full-journey specs locally instead of only a single targeted test. At minimum include `e2e/full-journey/onboarding/onboarding.spec.ts` and `e2e/full-journey/navigation/home.spec.ts`, and run `npm run test:e2e` if the change touches shared routing or mocked auth behavior.
- Before marking onboarding work complete, compare the changed flow against `PRODUCT-DEFINITION.md` and `ROADMAP.md`, then update stale Playwright expectations in the same PR. If a control is intentionally hidden or removed (for example onboarding name pickers), replace old visibility/editing tests with coverage for the new user-visible behavior and backend-submission state so CI does not fail on obsolete assertions.

### Running tests locally
```bash
cd projects/frontend
npx playwright install chromium
npm run test:e2e -- --project=chromium
# Specific file
npx playwright test --project=chromium e2e/full-journey/onboarding/onboarding.spec.ts
# Debug mode
npx playwright test --debug --project=chromium e2e/full-journey
```

### Help and encyclopedia screenshots (real FullHD)
- Use Playwright-generated screenshots for encyclopedia and help content. Do not use hand-drawn or external mockups when documenting in-game onboarding/factory guidance.
- Capture at exact FullHD viewport: `1920x1080`.
- **Screenshot specs are excluded from `npm run test:e2e` by default.** They live in `e2e/*-screenshots.spec.ts` and are only run via the dedicated command.
- Canonical command to generate all screenshots:
```bash
cd projects/frontend
CI=true npm run test:screenshots
```
- To run a single screenshot spec:
```bash
cd projects/frontend
CI=true npx playwright test --project=chromium e2e/docs/encyclopedia/encyclopedia-screenshots.spec.ts
```
- Screenshot spec files: `e2e/docs/encyclopedia/encyclopedia-screenshots.spec.ts`, `e2e/docs/help/forex-help-screenshots.spec.ts`, `e2e/docs/help/onboarding-help-screenshots.spec.ts`, `e2e/docs/help/sales-shop-help-screenshots.spec.ts`, `e2e/docs/help/stock-exchange-help-screenshots.spec.ts`.
- Output folder must be: `projects/frontend/docs/screenshots/encyclopedia-help/`.
- Required minimum captures:
  - `encyclopedia-onboarding-help-1920x1080.png`
  - `encyclopedia-factory-layout-help-1920x1080.png`
  - `encyclopedia-resources-definition-1920x1080.png`
  - `encyclopedia-onboarding-help-fullscreen-dialog-1920x1080.png`
- Screenshot quality rules:
  - Use production-mode Playwright run (`CI=true`) to match shipped styling.
  - Keep default app locale unless a locale-specific screenshot is explicitly required.
  - Do not crop UI chrome out of the screenshot; capture the full viewport for authenticity.
- **Never add `*-screenshots.spec.ts` files to the `testIgnore` exclusion list in `playwright.config.ts`.** The exclusion pattern `**/*-screenshots.spec.ts` is already set as `testIgnore` so these specs are automatically skipped by `npm run test:e2e`.

## Playwright E2E test quality requirements
- **Never push code with known failing tests.** If tests fail locally, fix them before pushing. Do not assume CI will behave differently. If there is a legitimate build-cache discrepancy, document it and investigate before pushing.
- **Strict mode: always scope `getByText` when text may appear in multiple elements.** Use `{ exact: true }` when matching a heading/label string that also appears as a substring in another element (e.g., inside paragraph hints). Alternatively use `page.locator('.step-card').getByText(...)` to scope the locator.
- **URL assertions must account for router query params.** If the component sets a `?step=...` query param on mount (e.g., via `router.replace({ query: { step: 'complete' } })`), assertions like `toHaveURL('/onboarding')` will fail because the actual URL is `/onboarding?step=complete`. Check the component's routing logic and assert the full URL including query params, or use a regex: `await expect(page).toHaveURL(/\/onboarding/)`.
- **Always run the full `npm run test:e2e` suite before reporting completion for any change that touches OnboardingView, auth routing, or the mock-api helper.** Targeted single-spec runs can miss cross-spec regressions.
- **Root-cause failures before bypassing them.** If a test is failing because the implementation behaves unexpectedly, fix the implementation or the test — do not change the assertion to match a broken behavior.

## Shared mock lot fixtures — premium mining vs starter onboarding

Root-cause of a quality failure (April 2026, PR #107 mining premium pricing):
- `makeDefaultBuildingLots()` was updated so `Industrial Plot A1` became a premium Iron Ore mine (~€32M) and a new affordable factory-only lot (`Factory Site B1`) was added, but onboarding and buy-building E2E tests still hardcoded `Industrial Plot A1` as the starter factory purchase path.
- The shared mock change also invalidated old exact-count assumptions (`4 lots`) and unscoped `getByText(/Population index/i)` assertions in other specs.
- `OnboardingLotSelector` emitted a Leaflet `_leaflet_pos` page error during rapid map-to-list or step transitions because the wizard reused/teared down Leaflet state too aggressively while the map animation path was still active.

**Rules to prevent recurrence:**
1. **When you change `makeDefaultBuildingLots()`, rerun every spec that depends on starter-lot affordability or exact lot counts.** At minimum this means `e2e/onboarding.spec.ts`, `e2e/city-map.spec.ts`, `e2e/buy-building.spec.ts`, then the full `npm run test:e2e` suite.
2. **Keep the shared mock aligned with the real seeded product flow.** Premium mine lots may be `FACTORY,MINE`, but the default mock must also include a separate affordable factory-only starter lot so onboarding can complete with starter capital.
3. **Do not hardcode premium mining lots as the starter factory choice in onboarding or buy-building E2E flows.** Use the affordable starter lot (`Factory Site B1`) for first-factory purchase journeys.
4. **When a shared mock gains a new default item, audit every assertion that depends on exact counts or repeated labels.** Replace broad `getByText(...)` calls with container-scoped assertions so strict mode does not break when the fixture grows.
5. **For Leaflet-based onboarding selectors, force separate component instances per wizard step and disable/stop map animations during teardown.** Rapid transitions between map/list or factory/shop steps must not emit page errors.

## E2E test quality — preventing selector failures

Root-cause of a quality failure (March 2026, PR #48 / global exchange):
- Two E2E tests were pushed with known failures ("ran out of time") because selectors were wrong.
- Test 1: `getByText(/Exchange:/)` matched multiple elements (one per city offer) — strict mode violation.
- Test 2: Used non-existent button text "Edit Layout" (real text: "Edit Building"), wrong section heading "New Configuration" (real: "Planned Upgrade"), and `getByLabel` on labels without `for` attributes.

Root-cause of a CI failure (March 2026, PR #82 / power grid — second attempt):
- Two encyclopedia tests failed in CI with `getByLabel('Language').selectOption('sk')` / `page.locator('#language-select').selectOption('sk')` — the element either resolved to the wrong type or timed out.
- Root cause: interacting with the LanguageSwitcher UI element in the header is unreliable in CI (different build artifacts, stale caches, strict mode issues).
- **Correct fix: use `page.addInitScript(() => localStorage.setItem('app_locale', 'sk'))` BEFORE `page.goto()`.** The i18n module reads `app_locale` from localStorage on startup (see `src/i18n/index.ts:detectLocale()`), so setting it before navigation gives a fully-localized page without any UI interaction.

**How to prevent these failures:**
1. **Never push E2E tests without running them first.** If Playwright tests can't run due to missing browser, install it: `npx playwright install --with-deps chromium`.
2. **Verify all button and heading text against the actual i18n keys.** Check `src/i18n/locales/en.ts` for exact English strings before writing `getByRole('button', { name: '...' })` or `getByRole('heading', { name: '...' })`.
3. **For `getByText` that may match multiple elements, always scope or use `.first()`.** Exchange offer items repeat per city; use `.locator('.exchange-offers-list').getByText(...)` or `.first()`.
4. **Labels without `for` attributes cannot be found with `getByLabel`.** Scope using `.locator('.config-field').filter({ has: page.getByText('Label Text') }).locator('input')` instead.
5. **To test locale/language changes, use `page.addInitScript(() => localStorage.setItem('app_locale', 'sk'))` before `page.goto()`.** Do NOT use `page.locator('#language-select').selectOption(...)` — the UI element can be unreliable across CI build variants.
6. **After placing a unit via the picker (`placeUnit`), `selectedCell` is reset to null.** The cell must be clicked again before the config panel is visible.
7. **Always run the targeted spec before `report_progress` with `CI=true`:** `CI=true npx playwright test --project=chromium e2e/<spec>.ts`. Only then run the full suite. Running without `CI=true` uses dev server which may behave differently from the production build used in CI.
8. **When you replace an existing UI workflow (for example inline selector to full-page dialog, or removing a field like `Lock to Vendor`), update every existing Playwright assertion that references the old UI in the same session.** Do not leave legacy expectations in the suite.
9. **Add a regression test for the new workflow itself, not just the old test rewritten.** Example: if purchase configuration moves to a full-page selector, add a test that opens the selector, chooses the item/vendor, saves, and verifies the persisted state.
10. **Do not assert on dialog fields after the dialog is closed.** If the user clicks `Done` in a full-page selector, assert against the persisted summary/state in the sidebar instead of a removed search input or closed overlay element.
11. **For mini-chart UIs, assert rendered data presence rather than per-bar visibility heuristics.** Prefer checking that the chart label is visible and that bars exist (count/title/style), because narrow bar divs inside compact charts may be reported as `hidden` by Playwright even when the chart rendered correctly. This applies equally to the chart container element itself (e.g., `role="img"` div): if the container has no explicit min-height in CSS and all child bars render at pixel heights, Playwright's `toBeVisible()` on the container can fail even though the data renders. Use `not.toHaveCount(0)` on the bar elements instead of `toBeVisible()` on the container. Example: `await expect(panel.locator('.mi-bar-profit-positive')).not.toHaveCount(0)` is reliable; `await expect(panel.locator('[aria-label="Gross Profit per Tick"]')).toBeVisible()` is not.
12. **Building unit fixtures must place the target unit at `gridX:0, gridY:0` if the test clicks `.grid-cell.first()`.** The building grid renders cells in row-major order; a unit at `gridX:1, gridY:1` is NOT the first rendered cell. Either use `gridX:0, gridY:0` for the target unit, or click the specific cell by coordinates.
13. **Dashboard badge/content tests must click the correct tab first.** `DashboardView` has per-company tabbed panels (overview, buildings, activity). The default tab is `'overview'`. Elements inside the `buildings` tab are rendered with `v-show=false` (i.e., `display:none`) when the tab is not active, and Playwright correctly reports them as `hidden`. Always call `await page.getByRole('tab', { name: 'Buildings' }).click()` before asserting badge or building-card elements on the dashboard.
14. **Authenticated dashboard tests must set `player.onboardingCompletedAtUtc`.** `DashboardView.vue` redirects to `/onboarding` when `auth.player.onboardingCompletedAtUtc` is null. If a test navigates to `/dashboard` without first setting `player.onboardingCompletedAtUtc = '2026-01-01T00:00:00Z'`, the page immediately redirects and the test fails with "element not found". Always set this field before calling `setupMockApi` for any test that navigates to `/dashboard`.
15. **When a `building-detail.spec.ts` helper enters edit mode from the read-only page, wait for either the pre-edit CTA or the post-edit heading and dismiss tutorial overlays before clicking.** The first-visit "Building Detail View" tooltip can block the `Edit Building` button in CI, so helpers must call `dismissTutorialTooltipIfPresent(page)` before the click instead of assuming the CTA is immediately usable.

## Guest onboarding quality — test all industries end-to-end, check MaxPrice vs exchange price

Root-cause of a silent production bug (March 2026, PR #93):
- `ConfigureStarterFactory` set `MaxPrice = product.BasePrice` on the raw-material purchase unit.
- For Food Processing (Bread), `BasePrice = 3m` but Grain's global exchange price in Bratislava is `~6m`.
- The purchasing phase silently skips the exchange when `exchangePrice > MaxPrice`, so the factory could never buy any Grain. The entire Food Processing supply chain was permanently broken at launch.
- This was not caught because supply chain end-to-end tests only covered Furniture. Healthcare and Furniture were unaffected because their product base prices exceeded their raw material exchange prices.

**Rules to prevent recurrence:**
1. **When setting `MaxPrice` on any purchase unit, compare it against the actual global exchange price for that resource in the target city.** Do NOT use `product.BasePrice` as a purchase cap unless you have verified it exceeds the exchange price for that industry's raw material.
2. **Always run supply chain tick tests for ALL starter industries, not just Furniture.** After calling `FinishOnboarding`, process at least 4 ticks and assert that shop purchase unit inventory fills and `PublicSalesRecords` are created for every seeded industry (FURNITURE, FOOD_PROCESSING, HEALTHCARE).
3. **When a feature covers multiple industries, add backend integration tests for each industry's full tick cycle** — not just a single "all three industries produce valid state" happy-path test.
4. **null MaxPrice means no cap (decimal.MaxValue in the purchasing phase)** — this is the safe default for starter factory purchase units and allows the unit to buy at market rate regardless of the product price.

## Test coverage quality — all industries must be covered at every layer

Root-cause of a gap (March 2026, PR #107):
- The configure-guide benchmark price test (asserting "$45" for Furniture) existed, but identical coverage for Food Processing ($3) and Healthcare ($50) was missing.
- This left a regression vector where the `configureGuideBasePrice` computed property or the `FinishOnboarding` GraphQL result could silently stop returning `basePrice` for non-Furniture industries without any test catching it.

**Rules to prevent recurrence:**
1. **When adding a test for one industry variant, always add equivalent tests for all other starter industries (FURNITURE, FOOD_PROCESSING, HEALTHCARE).** Do not stop at the first happy-path industry.
2. **When the configure-guide or wizard teaches a price/margin concept, assert the concrete numeric value for each industry** — not just that "some price" is shown.
3. **Backend `FinishOnboarding` result must include `selectedProduct.basePrice`** so the frontend configure-guide can show the industry-specific benchmark. Test this with a dedicated backend test covering all 3 industries.
4. **For any PRODUCT-DEFINITION.md or ROADMAP.md teaching moment** (price configuration, tick explanation, bank-balance display), add both a backend test validating the data is returned and an E2E test validating the data is displayed.

## City coverage — always test all three seeded cities

Root-cause of a gap (April 2026, PR #151 onboarding sandbox):
- The full onboarding flow was implemented and tested for all three starter industries (Furniture, Food Processing, Healthcare) but only for the default city (Bratislava).
- Prague was covered by one E2E test. Vienna (the third seeded city) had no dedicated E2E test and no backend integration test.
- The ROADMAP states "The game will start in single city and later other cities will be added" — all three seeded cities must be exercisable from day one.

**Rules to prevent recurrence:**
1. **When adding backend onboarding tests that use `GetCityIdByNameAsync()`, add at least one variant that uses Vienna** to prove the third city path works end-to-end.
2. **For any feature that uses city selection (onboarding, lot purchase, exchange), add at least one E2E test that explicitly selects Vienna** — not just Bratislava or Prague.
3. **`makeDefaultCities()` already includes Vienna (`city-vi`)**. When extending lot fixtures for city-specific tests, always add Vienna lots alongside Prague lots so the wizard is fully exercisable for all three cities.
4. **Asserting `.city-card` is rendered for all three cities on step 2** is a minimal sanity check that must exist as its own test, not just as a side effect of a longer flow test.

## Tick-refresh flicker prevention — always verify selectors against actual i18n labels before pushing E2E tests

Root-cause of a CI failure (April 2026, PR #261 flicker prevention):
- A new E2E test asserted `getByRole('button', { name: 'Save' })` after entering building edit mode.
- The actual button text is **"Store Upgrade"** (`t('buildingDetail.storeConfiguration')`), not "Save".
- The test passed lint and `npm run build` locally (since these don't execute Playwright), but failed in CI on every retry.

**Rules to prevent recurrence:**
1. **Always cross-check every `getByRole('button', { name: '...' })` against the actual i18n keys in `src/i18n/locales/en.ts` before writing the assertion.** Do not guess button labels; look them up.
2. **When verifying "edit mode is active", prefer the always-visible indicator.** For BuildingDetailView's planning section: the `getByRole('button', { name: 'Cancel Editing' })` and `getByRole('heading', { name: 'Planned Upgrade' })` are always visible when `isEditing = true`, whereas "Store Upgrade" is disabled when there are no draft changes (though still visible).
3. **Run `CI=true npx playwright test --project=chromium e2e/<spec>.ts` with the production build** to catch selector mismatches before `report_progress`. Running without `CI=true` uses the dev server which may behave differently.

## Mock-API combined query handler — always return all requested fields

Root-cause of mass dashboard test failures (May 2026, PR #192 / bank-account reconciliation):
- The mock-api `myCompanies` handler returned only `{ myCompanies: [...] }` even when the incoming GraphQL query was a combined dashboard query containing `myCompanies`, `gameState`, `myPendingActions`, and `cities` in one request body.
- `DashboardView.vue` sends all four fields in a single combined query via `gqlRequest<{ myCompanies, gameState, myPendingActions, cities }>(...)`.
- The mock handler matched `query.includes('myCompanies')` first and returned only `myCompanies`, leaving `initialData.gameState === undefined`.
- Line 224 `gameState.value = initialData.gameState` set the Pinia `useGameStateStore` ref to `undefined`, hiding the `v-if="gameState"` tick-clock widget and all other game-state-dependent UI.
- This caused 55 dashboard tests, 8 onboarding tests, and 9 more tests across other specs to fail — all because the dashboard's combined query was not fully handled by the mock.

**Rules to prevent recurrence:**
1. **When a mock handler for a specific field (e.g., `myCompanies`) fires, check whether the query string also includes other top-level fields** that the component requests in the same combined query. Return ALL requested fields in the response.
2. **The correct pattern for a combined-query handler:** build a `responseData` object and conditionally add each requested top-level field:
   ```ts
   const responseData: Record<string, unknown> = { myCompanies: player?.companies ?? [] }
   if (query.includes('gameState')) responseData.gameState = buildMockGameStatePayload(state.gameState)
   if (query.includes('myPendingActions')) responseData.myPendingActions = computePendingActions(state, player)
   if (query.includes('cities')) responseData.cities = state.cities
   return route.fulfill({ body: JSON.stringify({ data: responseData }) })
   ```
3. **A component that sets a Pinia store ref from a combined query result (e.g., `gameState.value = initialData.gameState`) will zero out the store if the mock does not return that field.** This silently hides all `v-if="gameState"` UI elements in the entire app for the duration of the test.
4. **When a mass test failure appears (many tests suddenly failing across many spec files), check if the root cause is a missing field in a combined mock response** before blaming individual test logic.
5. **After changing any mock handler, run the full spec file that uses the combined query** (e.g., `dashboard.spec.ts`) to catch regressions immediately.

## Mock-API `rankings` vs `companyRankings` substring collision

Root-cause of a latent mock bug (April 2026, PR #261):
- The mock-api `rankings` handler used `query.includes('rankings')` which also matched `companyRankings` queries because `'companyRankings'.includes('rankings') === true`.
- This caused all `companyRankings` GraphQL requests to be handled by the `rankings` handler which returned `{ data: { rankings: [...] } }` — the company rankings tab silently received wrong data.
- The existing company-rankings E2E test appeared to pass because a second `page.route()` with higher priority intercepted the request before the mock-api handler.

**Rules to prevent recurrence:**
1. **Whenever a query name contains another query name as a substring, the longer name MUST be excluded from the shorter check:** `query.includes('rankings') && !query.includes('companyRankings')`.
2. **Follow the same guard pattern as `isStandaloneMeQuery`** (already documented above for `me`/`gameServers`). Apply it to any pair where one query name contains another as a substring.
3. **After adding a new GraphQL query handler to mock-api, check whether the query name is a substring of any other query name** already in the mock. If so, add the exclusion guard immediately.
4. **Known pairs requiring exclusion guards:** `rankings` must exclude `companyRankings`; `me` must exclude `gameServers`, `mySubscription`, `prolongSubscription`, `fundBuildingBankAccount`, `assignBuildingBankAccount`; `rank` must exclude `rankings`; `company` must exclude `companyRankings`.

## isStandaloneMeQuery camelCase prefix trap — `buildingBankAccount` exclusion does NOT cover mutations with prefixes

Root-cause of a quality failure (April 2026, PR fixing suspension alert race condition):
- `isStandaloneMeQuery` had `!q.includes('buildingBankAccount')` to exclude the standalone query.
- `'fundBuildingBankAccount'.includes('buildingBankAccount')` = **FALSE** because after `fund`, the string has an uppercase `B` (`fundBuildingBankAccount` = `fund` + `Building` with capital B).
- JavaScript `String.includes()` is case-sensitive. The camelCase prefix `fund` makes `Building` start with uppercase `B`, which does NOT match the lowercase `b` in the exclusion string `buildingBankAccount`.
- Therefore, the `fundBuildingBankAccount` and `assignBuildingBankAccount` mutations fell through to the `me` handler, returning `{ me: {...} }` instead of the real mutation result.
- In `fundBuildingAccount()`, `result.fundBuildingBankAccount` was `undefined` → fell to `else { await fetchAccountInfo() }` with stale mock state (fund handler never ran) → suspension alert persisted alongside the "Transfer successful" message.
- The same camelCase-prefix trap applies to any mutation whose name is formed by prepending a verb (fund, assign, create, close, set, ...) to a noun that is an existing query name.

**Rules to prevent recurrence:**
1. **When adding an exclusion guard for `x` in `isStandaloneMeQuery`, also add explicit exclusions for every mutation of the form `verbX` (e.g., `fundX`, `assignX`, `createX`, `closeX`, `setX`).** The `!q.includes('x')` guard does NOT match `'fundX'` because JavaScript string search is case-sensitive and camelCase creates an uppercase letter at the boundary.
2. **The correct fix when discovering a new mutation that matches `isStandaloneMeQuery` is to add it as a named exclusion.** For `fundBuildingBankAccount` and `assignBuildingBankAccount`: `!q.includes('fundBuildingBankAccount') && !q.includes('assignBuildingBankAccount')`.
3. **A symptom of this bug is: clicking a mutation button shows "success" text BUT the reactive state is NOT updated AND a second GraphQL request is fired.** The "success" comes from the unconditional `fundSuccess.value = t(...)` line executing after the `me` response. The second request is `fetchAccountInfo()` called from the `else` branch (because `fundedAccount` is undefined). The stale state comes from the mock never applying the mutation.
4. **When writing a mock `if` handler for a query `foo`, also check if any mutation `verbFoo` (verb + capitalized foo) would pass your `q.includes('foo')` check.** They won't — but check whether they pass ALL OTHER conditions in `isStandaloneMeQuery`. If so, add explicit exclusions.
5. **Verify mock handler correctness by running a targeted spec that asserts the post-mutation state**, not just that a "success" UI element appears. E.g., after funding, assert the suspension alert is HIDDEN and the balance shows the new value.

## Playwright browser version mismatch — always install from project's package.json, not globally

Root-cause of a quality failure (April 2026, PR #287 trend-aware demand):
- The previous session ran `npx playwright install --with-deps chromium` which installed chromium_headless_shell-1217.
- The project's `package.json` requires `@playwright/test@1.51.x` which needs chromium_headless_shell-1208.
- All E2E tests failed with "Executable doesn't exist at .../chromium_headless_shell-1208/..." because the wrong version was installed.
- The agent abandoned E2E validation when tests timed out, not realizing the root cause was a version mismatch.

**Rules to prevent recurrence:**
1. **Always install Playwright from within the project directory:** `cd projects/frontend && npx playwright install chromium`. This reads the version from the project's own `node_modules/@playwright/test` and installs the correct browser version.
2. **Never use `npx playwright install --with-deps` from outside the project directory.** The global `npx playwright` may use a different version than what the project requires.
3. **After E2E tests fail with "Executable doesn't exist", the root cause is always a browser version mismatch**, not a test code issue. Fix by running `npx playwright install chromium` from the project directory.
4. **The correct CI-equivalent command is:** `cd projects/frontend && npx playwright install chromium && CI=true npx playwright test --project=chromium`.

## Renewable power + weather quality — deterministic backend tests and complete E2E mocks

Root-cause of a CI failure (April 2026, PR #64 / power plant weather forecasts):
- `PowerDistribution_WithShortage_BuildingsConstrained` used a `SOLAR` plant with `PowerOutput = 8m` but did not seed any weather row.
- In CI, the current tick's solar factor reduced effective output below 50% of demand, so the buildings correctly became `OFFLINE` instead of `CONSTRAINED`.
- The shared Playwright mock API also had no `cityWeatherForecast` handler, so the new city-map renewable weather UI had no dedicated coverage and the mock drifted from the real GraphQL surface.

**Rules to prevent recurrence:**
1. **Threshold tests for city-wide power statuses must use deterministic supply.** If the assertion is about the 50%/100% threshold itself, use a non-weather plant (`COAL`, `GAS`, `NUCLEAR`) or seed the exact weather row for the current tick.
2. **Any backend test that verifies `SOLAR` or `WIND` output must create `CityWeatherForecast` rows for `GameState.CurrentTick`** before processing ticks, then assert the weather-adjusted result explicitly.
3. **When shipped UI starts calling a new GraphQL query, update `projects/frontend/e2e/helpers/mock-api.ts` in the same session.** Do not rely on `catch { ... = null }` in the component; add the real mock handler and cover it with Playwright.
4. **For power-plant weather work, add at least one E2E that proves both the renewable outlook UI and the purchase flow** (weather panel visible → plant type badge visible → purchase succeeds).

## Currency format changes — scan ALL E2E specs before pushing

Root-cause of CI failures (April 2026, PR #74 / multi-currency ledger):
- My changes to `FinancialSummaryCard.vue` and `LedgerView.vue` correctly switched from hardcoded `$` to ISO 4217 `€` for EUR amounts.
- Two E2E tests in unrelated spec files (`dashboard.spec.ts:1396` and `stock-exchange.spec.ts:938`) still asserted the old `$` currency symbol, causing them to fail in CI even though the underlying feature worked correctly.
- These assertions were in tests written before my changes, targeting a component that previously used a hardcoded dollar sign.

**Rules to prevent recurrence:**
1. **Before pushing any PR that changes a currency symbol, amount formatter, or `Intl.NumberFormat` call in any shared component, run `grep -rn "'\\\$[0-9]\|ContainText.*'\\\$\|getByText.*'\\\$" e2e/` across ALL spec files.** Update every assertion that relied on the old currency symbol.
2. **The same applies to `PersonalLedgerView`, `FinancialSummaryCard`, `LedgerView`, and any other component whose currency format changes.** If a component switches from USD (`$`) to EUR (`€`) or any other ISO code, the grep must cover all specs — not just the spec that directly tests the component.
3. **A safe assertion pattern for currency amounts uses the ISO code** (e.g., `€6,060.00` or `CZK 30,000.00`) rather than `$6,060.00`, which is fragile and will break on any locale or currency change.
4. **After finding and updating all affected assertions, run the full `npm run test:e2e` suite locally** to confirm no remaining `$`-based assertions fail before `report_progress`.
5. **Infrastructure rule:** when a component is updated to use `Intl.NumberFormat`, its default currency changes. EUR formats amounts with `€` prefix in `en` locale (not `$`). CZK formats as `CZK X,XXX.XX` in `en` locale (not `Kč`). Always verify the exact output of `Intl.NumberFormat` for the target locale/currency before writing assertions.

## Mock-api abbreviation checks — never use abbreviations that are substrings of GraphQL type names

Root-cause of a CI failure (April 2026, PR #enforce-bank-account-guidance):
- The `unitUpgradeInfo` mock handler used `query.includes('UUI')` as a shorthand check.
- `'UUID'.includes('UUI') === true` — every GraphQL query that has a `UUID!` parameter (e.g. `buildingBankAccount($buildingId: UUID!)`) was falsely matched by the `unitUpgradeInfo` handler.
- The `buildingBankAccount` query fell through and received `{ unitUpgradeInfo: ... }` response data, so `result.buildingBankAccount` was `undefined` and the panel rendered empty.
- All 4 bank-account E2E tests failed with "panel content is empty".

**Rules to prevent recurrence:**
1. **Never use abbreviations in `query.includes(...)` checks when the abbreviation is a substring of any common GraphQL type name.** `UUID` contains `UUI`, `gameServers` contains `me`, `companyRankings` contains `rankings` — all documented with exclusion guards already.
2. **Use the full operation name** (e.g. `query.includes('unitUpgradeInfo')`) rather than shortened forms. Abbreviated checks save nothing and cause hard-to-diagnose cross-handler pollution.
3. **When adding a new mock handler, search for any existing handler whose `query.includes(...)` condition could match the new query's operation name or its parameter types.** Run a quick sanity check: does any existing substring appear inside `operationName` or inside type annotations like `UUID!`, `String!`, `Int!`?

## E2E fixture isolation and onboarding auto-advance assertions

Root-cause of CI instability (April 2026, PR #190 follow-up):
- `makeDefaultResources()` returned module-level object references (`woodResource`, `grainResource`, `chemResource`) directly.
- Tests that mutated a resource fixture in one spec leaked state into later specs in the same Playwright worker, causing order-dependent failures (for example empty/incorrect exchange rows in full-suite runs while isolated runs stayed green).
- Onboarding city-selection tests still asserted `.city-card.selected` after click, but the current flow auto-advances city selection directly to the IPO step, so the city card is unmounted before class assertions run.

**Rules to prevent recurrence:**
1. **All shared mock factory helpers must return fresh cloned objects, never exported singleton objects.** For arrays of entities use object cloning per item (for example `{ ...woodResource }`) so test-local mutations cannot leak across specs.
2. **When adding or editing `makeDefault*` helpers in `e2e/helpers/mock-api.ts`, add/keep a regression test proving call isolation** (mutate result A, assert result B remains unchanged).
3. **For onboarding flow tests, assert durable step outcomes (next-step heading/URL/state), not transient selected classes on unmounted step cards.** City-card click assertions must validate transition to IPO step rather than `.selected` class persistence.
4. **If a test fails only in full-suite parallel mode but passes in isolation, treat it as shared mutable fixture leakage first.** Inspect module-level constants returned by factory helpers before changing app logic.

## Tailwind CSS migration — preserve all E2E selector classes, never break dark-mode defaults

Root-cause of CI failures (April 2026, PR #128 Tailwind migration):
- `OnboardingView.vue` was migrated from 1,366 lines of scoped CSS to Tailwind utilities. During migration, 13 CSS classes used exclusively as Playwright locator hooks (`.check-icon`, `.budget-grid`, `.summary`, `.empty-state-message`, `.city-currency`, `.unit-chain-arrow`, `.unit-chain-icon`, `.business-live-panel`, `.first-sale-celebration`, `.next-tick-process-list`, `.mission-blockers`, `.milestone-error`, `.card-desc`, `.card-why`) were removed from the template because the scoped styles that styled them were deleted. 55 E2E tests failed.
- `theme.ts` `detectPreferredTheme()` checked `window.matchMedia('(prefers-color-scheme: light)')` as a fallback. In CI headless Chromium the OS preference is `light`, so Vue hydration called `init()`, which overwrote the HTML-level `data-theme="dark"` with `light`. 2 theme-contrast tests failed.

Root-cause of CI failures (April 2026, PR #326 Tailwind migration increment 2 — LeaderboardView et al.):
- A delegated agent migrated five views using sub-agents. Each sub-agent only scanned the locator calls it knew about, missing classes found only via `.filter({ hasText: ... })`, `.locator('table[...]').locator('.class')`, or nested `.locator('.parent').locator('.child')` chains.
- Missing classes: `.overhead-tip` (the overheadReduceTip paragraph in CompanySettingsView), `.leaderboard-tick-chip`/`.leaderboard-tick-value` (tick chip in LeaderboardView), `.salary-local-currency-note`/`.salary-impact-hint` (salary note paragraphs in CompanySettingsView), `.stat-card` (hero stat cards in ManufacturingEncyclopediaView), `.tax-cell` (td cells in the tax history table in PersonalLedgerView), `.news-card-unread` (unread article class in NewsView).
- **The grep command** `grep -oP "locator\('\.[a-z][a-z0-9-]+'\)" e2e/*.spec.ts` only catches **direct** `.locator('.class')` calls. It MISSES: `.locator('table[aria-label="..."]').locator('.class')`, `.filter({ has: page.locator('.class') })`, and `toHaveClass(/classname/)` assertions. Use a broader grep to catch all of these.

**Rules to prevent recurrence:**
1. **Before committing any Tailwind CSS migration, grep all E2E spec files for CSS class selectors used as Playwright locators (`locator('.<class>')`) and verify each one is still present in the migrated template.** The command: `grep -oP "locator\('\.[a-z][a-z0-9-]+'\)" e2e/*.spec.ts | grep -oP '\.[a-z][a-z0-9-]+'` extracts all hook classes. Each must appear in the Vue template as a literal class string.
2. **Also run a broader grep that catches nested locator chains, toHaveClass assertions, and filter patterns:**
   ```bash
   grep -hoP "\.[a-z][a-z0-9-]+" e2e/*.spec.ts | grep -v "^\./" | sort -u
   ```
   Cross-check every result against the migrated template's class attributes before pushing.
3. **E2E hook classes are NOT styling classes — they must be preserved even when the scoped CSS that styled them is deleted.** When migrating a component to Tailwind, keep any class that appears as a Playwright locator selector as a no-op class (e.g. `class="check-icon"`) alongside the new Tailwind utilities.
4. **The game is dark-first. Never add `prefers-color-scheme` to `detectPreferredTheme()`.** CI headless browsers report `light` as the system preference. Only an explicit `localStorage.getItem('app_theme') === 'light'` should activate light mode. The inline `<script>` in `index.html` already implements this correctly — the Pinia store's `init()` must match the same logic.
5. **After migrating any view to Tailwind, run the full targeted E2E spec** (`CI=true npx playwright test --project=chromium e2e/<spec>.ts`) before `report_progress`. Running only the build check (`npm run build`) is insufficient — Tailwind builds fine even when hook classes are missing.
6. **When adding theme toggle functionality, always add E2E tests that verify:** toggle is visible, clicking toggles `data-theme`, preference persists in `localStorage`, stored preference is respected on reload, and light/dark token values are correct.
7. **When migrating via sub-agents, always consolidate class audit in the orchestrating agent, not the sub-agents.** Run `grep -rn "locator\|toHaveClass\|filter" e2e/*.spec.ts | grep -oP "\.[a-z][a-z0-9_-]+"` in the main session and verify every class is present in the migrated files before calling report_progress.

## Stock exchange E2E — seed USD settlement accounts and use current context-switcher selectors

Root-cause of Playwright failures (April 2026, stock exchange follow-up):
- `StockExchangeView.vue` now requires a USD settlement bank account for the active PERSON or COMPANY trade context before buy/sell actions can succeed.
- Several `stock-exchange.spec.ts` tests still used the legacy cash-only fixture model and did not seed `state.myBankAccounts`, so the trade panel showed `Select settlement account` and the expected buy/sell success states never appeared.
- The header account switcher was also migrated to `ContextSwitcher.vue` (`.ctx-switcher`, `.ctx-trigger`, `.ctx-account-name`), but some tests still asserted the old `.account-switcher` / `.account-trigger-name` classes.

**Rules to prevent recurrence:**
1. **Any stock-trading E2E that expects a successful buy or sell must seed `state.myBankAccounts` with a USD settlement account for the active trade context.** PERSON trades need `ownerType: 'PERSON'`; COMPANY trades need `ownerType: 'COMPANY'` plus the matching `companyId`.
2. **When a stock-exchange test expects a person-account error like `Not enough personal cash`, still seed a USD personal settlement account.** Otherwise the UI will fail earlier with `Select settlement account`, masking the real scenario under test.
3. **Navbar account-switcher tests must use the current `ContextSwitcher` selectors** (`.ctx-switcher`, `.ctx-trigger`, `.ctx-account-name`) or an accessible label, not the removed `.account-switcher` / `.account-trigger-name` markup.
4. **If a stock-exchange trade test unexpectedly shows `Select settlement account`, diagnose fixture drift before touching trade logic.** The likely fix is missing `myBankAccounts` seed data, not the buy/sell mutation path itself.

## Mock type completeness — always include all GraphQL-returned fields in mock types

Root-cause of E2E test failures (May 2026, PR #192 / collateral currency format):
- `MockCollateralBuilding` in `e2e/helpers/mock-api.ts` was missing the `currencyCode` field.
- The backend `myCollateralBuildings` GraphQL query returns `currencyCode` on each building.
- `BankLoanRequestView.vue` uses `formatCurrency(b.appraisedValue, b.currencyCode)` to display amounts.
- Without `currencyCode` in the mock, `b.currencyCode` was `undefined` → `formatCurrency` defaulted to USD (`$`) instead of the city's currency (EUR = `€`).
- The E2E test correctly asserted `€400,000` but the actual UI showed `$400,000`.

**Rules to prevent recurrence:**
1. **When a GraphQL query returns a new field, add it to the corresponding `Mock*` type in `e2e/helpers/mock-api.ts` in the same commit.** Do not add a field to the GraphQL query without updating the mock.
2. **Currency-displaying components that accept `currencyCode` as a prop or field must always have that field populated in E2E fixtures.** Missing `currencyCode` silently falls back to USD which causes `$` vs `€` failures.
3. **When adding or updating a `Mock*` type, scan the corresponding GraphQL query for all returned fields and verify each one is present in the type.** Add optional (`?`) fields for newly-added GraphQL fields to maintain backward compatibility with existing fixture objects.
4. **After adding a currency-rendering component to a view, search for all existing E2E tests that render that view and verify their mock fixtures include `currencyCode`.** A missing currency code will always produce `$` (USD fallback) which will fail any test that asserts a non-USD currency symbol.

## E2E text selectors — match the exact i18n translation, not a simplified version

Root-cause of an E2E test failure (May 2026, PR #192 / marketing-analytics unauthenticated state):
- `marketing-analytics.spec.ts` used `page.getByText(/login/i)` expecting to match the login-required message.
- The i18n key `auth.loginRequired` translates to "Please log in to continue." which contains "log in" (two words with a space) — NOT "login" (single word).
- JavaScript regex `/login/i` matches the literal 5-character sequence "login" and does NOT match "log in" (which has 6 characters: l-o-g-space-i-n).
- The navigation header's login button is "Sign In" (also no match for `/login/i`).
- The test always failed: "element(s) not found" on every run.

**Rules to prevent recurrence:**
1. **Before writing `page.getByText(/pattern/i)`, look up the exact i18n translation in `src/i18n/locales/en.ts` and use a pattern that actually matches the translation.** Do not guess from memory.
2. **"Log in" (two words) and "login" (one word) are different strings.** `auth.loginRequired` = "Please log in to continue." which requires `/log in/i` or `/please log in/i`, not `/login/i`.
3. **When testing unauthenticated state, prefer asserting the page-level empty-state message** (e.g. `page.locator('.ca-empty-state')` visible, or `page.getByText(/please log in/i)`). Do not rely on navigation header elements whose text depends on the header implementation.
4. **Immediately before pushing any new E2E test, run it in isolation** with `CI=true npx playwright test --project=chromium e2e/<spec>.ts --grep "test name"` to verify the selector actually resolves to a visible element.

## E2E DOM-order assertions — wait for post-loading content before `page.evaluate`

Root-cause of a CI failure (May 2026, PR #335 / race benchmark follow-up):
- `forex-exchange.spec.ts` asserted DOM order using `page.evaluate()` immediately after `page.goto('/forex?tab=rates')`.
- The Forex page still showed the loading state (`Loading...`) in CI retries, so `.rates-table` and `.rates-chart-section` were both absent.
- The evaluate callback returned `null`, causing `expect(order).not.toBeNull()` to fail even though UI structure was correct once loading finished.

**Rules to prevent recurrence:**
1. **Before any DOM-order or structural assertion done via `page.evaluate`, explicitly wait for both target selectors to be visible.** Example: `await expect(page.locator('.rates-table')).toBeVisible()` and `await expect(page.locator('.rates-chart-section')).toBeVisible()`.
2. **Do not treat `page.goto()` completion as data-load completion** on pages with async GraphQL fetches and loading spinners.
3. **When a test occasionally returns `null` from `document.querySelector(...)`, first inspect the error-context snapshot for loading state** before changing app logic.

## Nav link title conflicts — `aria-label` overrides `title` for Playwright accessible name

Root-cause of repeated CI failures (May 2026, PR #451 Market Dashboard):
- The Market nav link was added with `title="Market Dashboard"`. The Dashboard nav link already had `title="Dashboard"`.
- Playwright's `getByRole('link', { name: 'Dashboard' })` does **partial** matching by default — "Market Dashboard" contains "Dashboard", so it matched both links, causing a strict-mode violation.
- Even after switching to `title="Market"` and adding `aria-label="Market Dashboard"`, the aria-label made the accessible name "Market Dashboard" again (aria-label overrides title for accessible name computation).
- Only using `{ name: 'Dashboard', exact: true }` in the E2E test reliably distinguishes the Dashboard link from the Market Dashboard link.
- The responsive-layout overflow was triggered at 1920px by the extra nav icon; reducing `.desktop-nav-links` gap from `1.5rem` to `1.25rem` fixed it.

**Rules to prevent recurrence:**
1. **When adding a nav link whose title/aria-label contains an existing nav item's name as a substring, immediately add `exact: true` to all E2E selectors that target the original nav item.** Example: adding "Market Dashboard" requires updating `{ name: 'Dashboard' }` → `{ name: 'Dashboard', exact: true }`.
2. **`aria-label` takes precedence over `title` for accessible name computation.** If a link has both, `getByRole` uses the `aria-label` value. Plan nav-link accessible names to avoid substring conflicts.
3. **When a new nav icon is added, run the responsive-layout E2E test at 1920px viewport immediately** (`npx playwright test responsive-layout`) to confirm no overflow. If overflow occurs, reduce the `.desktop-nav-links` gap.
4. **Before declaring nav changes "done", run both `home.spec.ts` and `responsive-layout.spec.ts`** — they are the canonical checks for nav strict-mode violations and layout overflow.
5. **Always merge `origin/main` into the PR branch at the start of every session** to catch conflicts early, especially in shared files like `AppHeader.vue`, locale files, and `mock-api.ts`.

## Catalog-image rollout quality gate — prevent CI/E2E drift after image-source changes

Root-cause of quality regression (May 2026, PR #499 catalog images):
- Catalog images were intentionally migrated from generated `data:image/svg+xml` URLs to static WebP assets under `/assets/...`.
- Existing E2E assertions in `building-detail.spec.ts` still required `^data:image/svg+xml`, so Playwright CI failed even though runtime behavior was correct.
- Another failure came from click interception in purchase-selector tests: tutorial tooltip overlays (`Got it`) occasionally covered the dialog `Done` button in CI.
- Password-reset E2E also showed intermittent failures from brittle exact-text status checks with short timeout.

Rules to prevent recurrence:
1. **When changing image source format (data URL → static asset or vice versa), update all E2E assertions that validate `img[src]` format in the same PR.** Prefer `non-empty src` or explicit expected asset pattern over format-specific regex unless format is contractually required.
2. **For dialog flows in `building-detail.spec.ts`, dismiss blocking tutorial overlays before critical clicks (`Done`, `Save`, `Confirm`).** Use a shared helper to close `Got it` tooltip when visible.
3. **Password-reset E2E must force locale deterministically (`app_locale='en'`) and assert success via role/status regex with adequate timeout, not fragile exact literal matching with short timeout.**
4. **For catalog image changes, minimum Playwright coverage must include both:** (a) image renders with non-empty `src`; (b) broken image path triggers fallback placeholder.

## Vite SVG inlining and E2E fallback assertions — account for data URI resolution

Root-cause of a CI failure (May 2026, PR #499 follow-up):
- Catalog images were migrated from `.webp` to `.svg` files. Vite's default `assetsInlineLimit` (4096 bytes) inlines SVG files smaller than 4KB as `data:image/svg+xml,...` data URIs instead of emitting them as separate asset files.
- The E2E test `encyclopedia-images.spec.ts` asserted `toHaveAttribute('src', /fallback/i)` after triggering an image error, expecting a URL containing "fallback". But the fallback SVG was inlined as a data URI that does not contain the word "fallback".
- Two auth E2E tests (`cookie-session-security.spec.ts` and `oidc-callback.spec.ts`) were added in PR #485 but broken by the follow-up commit `8a7af48` which re-added `localStorage.setItem('auth_token', ...)` to `applyStoredSession`. The cookie-session test expected `auth_token` to be null in localStorage, but the code stores it for `initFromStorage()` bootstrap. The OIDC test expected `masterSessionAttempted === true` but `VITE_MASTER_GRAPHQL_URL` is empty in CI, so `establishOptionalCookieSession` returns early.

Rules to prevent recurrence:
1. **When asserting fallback image src in E2E tests, match both URL patterns and data URIs:** use `/fallback|data:image\/svg\+xml/i` instead of just `/fallback/i`. Vite inlines small assets as data URIs.
2. **When a code change re-adds localStorage writes that a test assumes are absent, update the test in the same commit.** The test assertion must match the shipped behavior.
3. **When a test depends on `VITE_MASTER_GRAPHQL_URL` being set, either set it in the test env or make the assertion conditional.** An empty master URL causes `establishOptionalCookieSession` to return early without making any request.

## World-map city unlock mock parity — do not let `getCities` silently fall back to `cities`

Root-cause of a CI failure (May 2026, PR #523 city expansion unlocks):
- `WorldMapView.vue` first requests `getCities` (with unlock fields) and only falls back to `cities` if that richer query fails.
- The Playwright mock supported `cities` and `cityUnlockStatuses` but not `getCities`, so the page silently fell back to the older query shape during E2E.
- Because the fallback payload omitted `isUnlocked`, the world map treated even starter cities as locked and the spec asserted the stale sidebar CTA text instead of the modal CTA.

**Rules to prevent recurrence:**
1. **Whenever shipped UI starts querying `getCities` (or any richer replacement for an older query), add mock-api support for that exact GraphQL field in the same PR.** Do not rely on fallback queries in E2E.
2. **Default city fixtures must encode the real progression contract.** Berlin and Warsaw should be locked by default in Playwright fixtures with their unlock thresholds, while starter cities remain unlocked.
3. **World-map expansion tests must click the named locked city they are validating** (for example Berlin), not `cityButtons.first()`, because list order plus starter cities make first-item assertions brittle.
4. **When a view has both a sidebar CTA and a modal CTA, verify the exact currently rendered i18n string before writing the Playwright selector.** In the world-map modal the correct text is `Grow your company to unlock`, not `Start expanding here`.
