# Gameplay and economy

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/gameplay.md`) and read only the sections you need.

## Game domain model
This is a Capitalism II-style multiplayer economic strategy game. Key entities:

### Core entities (in `Api/Data/Entities/`)
- **Player**: Registered user with email, displayName, passwordHash, role (PLAYER/ADMIN).
- **Company**: Player-owned corporation with name. In the target money model, spendable funds must live in bank accounts, not as direct `Player` or `Company` cash balances. One player can own multiple companies.
- **Building**: Placed in a city, owned by a company. Types: MINE, FACTORY, SALES_SHOP, RESEARCH_DEVELOPMENT, APARTMENT, COMMERCIAL, MEDIA_HOUSE, BANK, EXCHANGE, POWER_PLANT.
- **BuildingUnit**: A 4×4 grid slot inside a building. Types: MINING, STORAGE, B2B_SALES, PURCHASE, MANUFACTURING, BRANDING, MARKETING, PUBLIC_SALES, PRODUCT_QUALITY, BRAND_QUALITY. Units can be linked (right, down, diagonal).
- **City**: Game world location with population, rent rates, and available resources.
- **ResourceType**: Raw materials (Wood, Iron Ore, Coal, Gold, Chemical Minerals, Cotton, Grain, Silicon). Categories: RAW_MATERIAL, MINERAL, ORGANIC.
- **ProductType**: Manufactured goods. Industries: FURNITURE, FOOD_PROCESSING, HEALTHCARE, ELECTRONICS, CONSTRUCTION. Starter industries: FURNITURE, FOOD_PROCESSING, HEALTHCARE.
- **ProductRecipe**: Links products to required resources with quantities.
- **Brand**: Company branding with scope (PRODUCT, CATEGORY, COMPANY), awareness, and quality.
- **Inventory**: Tracks resources/products in buildings with quantity, quality, and brand.
- **GameState**: Singleton tick-based game clock with tax cycle and rate.
- **ExchangeOrder**: Buy/sell orders on the commodity exchange.

### Seed data
The game is seeded with:
- 8 resource types (Wood, Iron Ore, Coal, Gold, Chemical Minerals, Cotton, Grain, Silicon)
- 3 cities (Bratislava SK, Prague CZ, Vienna AT) with per-city resource abundances
- 7 starter products (Wooden Chair, Wooden Table, Wooden Bed, Bread, Flour, Basic Medicine, Bandages) with recipes

## Currency and bank-account model
- Treat bank accounts as the only money container in the target design. Do not introduce or preserve new gameplay logic that stores spendable money directly on `Player` or `Company` balances.
- Each currency should have one government bank. Bank account numbers must be unique 16-digit identifiers within the game server.
- Every building must have a bank account in its city currency. If a payable action targets a building without one, the backend must create the account before settlement.
- All monetary movement must settle as bank-account-to-bank-account transfers and be visible in both the ledger and bank statement review. This includes onboarding funding, lot purchases, unit purchases, FX swaps, stock trades, dividends, taxes, transport costs, and monetization credits.
- FX exchange UX must allow selecting source and destination bank accounts, display current balances in the selectors, and default to the swap tab.
- Affordability checks, recommended prices, transportation costs, onboarding prices, and unit prices must use FX-adjusted local-currency amounts tied to the debited bank account. Do not rely on same-nominal numbers across cities.

## Startup pack and monetization conventions
- StartupPackOffer entity is in `projects/Api/Data/Entities/StartupPackOffer.cs` with states: `PENDING` (pre-onboarding), `ELIGIBLE` (offer active), `SHOWN`, `DISMISSED`, `CLAIMED`, `EXPIRED`.
- StartupPackService is in `projects/Api/Utilities/StartupPackService.cs`. It handles activation (idempotent), expiry calculation, and claim with bank-account credit + pro entitlement.
- The offer is activated in `completeOnboarding` and `finishOnboarding` mutations when `OnboardingCompletedAtUtc` is set.
- Backend GraphQL exposes `startupPackOffer` query on the authenticated player and mutations `markStartupPackOfferShown`, `dismissStartupPackOffer`, `claimStartupPack`.
- Frontend analytics hooks are in `src/lib/startupPackAnalytics.ts`. Always call these when displaying, dismissing, or claiming the offer.
- The frontend timer is derived from `expiresAtUtc` (authoritative backend timestamp) – never use `setTimeout` alone for expiry display.
- Offer banner appears in `DashboardView.vue` for ELIGIBLE/SHOWN/DISMISSED states; offer UI also appears in `OnboardingView.vue` completion step.

## Onboarding product-proof quality — green CI is not enough

Root-cause of a quality failure (March 2026, PR #51 onboarding follow-up):
- The branch had green backend, unit, and Playwright suites, but the completion-step UX still did not *prove* the business launch outcome clearly enough for product review.
- The onboarding guide used generic copy for pricing/time instead of explicit business context (for example the numeric starter price target and the current simulation tick).
- Review feedback was therefore about product-definition alignment and proof quality, not just red CI.

**When a first-session or guided-flow feature is "green but not ready":**
1. Re-read the relevant PRODUCT-DEFINITION.md and ROADMAP.md acceptance text and inspect the actual rendered UI, not just the tests.
2. Verify the completion state exposes the concrete business context a player needs (paying bank-account balance, numeric price target, current tick/time, next action).
3. Add or tighten E2E assertions for those concrete values so future regressions are caught.
4. Add backend assertions for authoritative starter configuration values when the guided flow depends on them (for example min/max prices, product/resource bindings, and unit links).
5. Do not respond to product-review feedback with "tests already pass" alone — prove the player-visible outcome and then update the PR description accordingly.

## Starter industry card UX quality — ROADMAP requires fantasy, first product, and why-choose

Root-cause of a UX gap (March 2026, PR #93):
- Industry card descriptions were a single bland sentence: "Craft wooden furniture from harvested timber."
- The PRODUCT-DEFINITION.md and ROADMAP.md explicitly require: "Each option should explain the fantasy, likely first product, and why a player might choose it."
- No tests verified the content quality of the industry cards.

**Rules to prevent recurrence:**
1. **When implementing any wizard selection step (industry, city, product), match the PRODUCT-DEFINITION.md and ROADMAP.md content requirements exactly.** For industry cards this means: fantasy description, first product name + price, and a "why choose" tagline.
2. **Industry descriptions must use i18n keys** (not hardcoded English strings in the component) so all three locales (en, sk, de) are kept in sync.
3. **Add E2E tests that assert the specific content values** (product names, key description words, why tags) are visible on the cards — not just that the cards are rendered.
4. **The `.card-first-product` badge is the canonical selector** for industry first-product hints; `.card-why` is the canonical selector for the tagline. Tests must use these selectors when verifying card content.

## Encyclopedia / discovery-layer quality — cover all industry chains end-to-end

Root-cause of a quality failure (March 2026, PR #109):
- The manufacturing encyclopedia feature was already implemented on `main`. The agent verified all 240 E2E tests and 236 backend tests passed but did not add missing cross-industry coverage.
- Existing backend tests covered only Wood (Furniture) and Silicon (Electronics) chains. No tests for Grain→Bread (Food Processing) or Chemical Minerals→Basic Medicine (Healthcare) chains existed.
- Existing E2E tests covered only the Wood/Furniture chain for the "discovery journey" and lacked Food Processing and Healthcare journey tests and mobile viewport coverage.
- The ROADMAP explicitly requires ALL production combinations to be visible. "All combinations" means every industry chain, not just the first one tested.

**Rules to prevent recurrence:**
1. **For any encyclopedia, catalog, or discovery feature: add backend and E2E tests for EVERY industry chain**, not just the first one you verify. Specifically for the starter industries: FURNITURE (Wood→Wooden Chair), FOOD_PROCESSING (Grain→Bread), and HEALTHCARE (Chemical Minerals→Basic Medicine).
2. **Always add an E2E test for mobile viewport** (375px wide) when the PRODUCT-DEFINITION.md or ROADMAP.md specifies that mobile/tablet layouts must be supported. The test should navigate to the key screen, interact with search/filter, and confirm relationship data is visible without horizontal overflow.
3. **When a backend test uses `slug: "wood"` as the only example, it is not sufficient for PRODUCT-DEFINITION.md or ROADMAP.md alignment.** Add parallel tests for `grain` and `chemical-minerals` slugs to prove all starter industry chains are queryable.
4. **The quality bar for "done" on a discovery feature is**: all starter industry chains are navigable (resource detail → downstream product detail) in both E2E and backend tests, mobile viewport is covered, and all 8 resource slugs are verified as present.

## Exchange / market feature quality — cross-industry tick-engine coverage required

Root-cause of a quality gap (March 2026, PR #115 city global exchange):
- The exchange feature was already implemented on `main`. The initial agent session pushed only an "Initial plan" commit with NO code changes.
- The agent correctly identified the implementation existed but failed to add meaningful new coverage: per-industry tick-engine tests for Grain (Food Processing) and Chemical Minerals (Healthcare) exchange purchasing were missing.
- Backend tests only verified Wood purchasing from exchange; the other two starter industries had no tick-engine exchange tests.
- E2E tests lacked: authenticated post-onboarding player discovery, error state visibility, abundance percentage display, quality-vs-abundance correlation, and best-offer selection by delivered price.

**Rules to prevent recurrence:**
1. **For any market or sourcing feature, add tick-engine tests for ALL three starter industries** (Wood/Furniture, Grain/Food Processing, Chemical Minerals/Healthcare). A single `resourceSlug: "wood"` test does not prove Grain or ChemMinerals work.
2. **Always add E2E tests for**: authenticated player discovery (post-onboarding access), error state when API fails, data quality display (abundance/quality percentages), and city-level differentiation proofs.
3. **Verify all 8 seed resource slugs appear in exchange listings** via a dedicated backend test — not just the 3 starter industry inputs.
4. **Exchange quality must be tested against seed abundance data** — higher abundance resources (Wood at 0.7) must produce higher quality than lower abundance resources (ChemMinerals at 0.3) in the same city.
5. **When the diff vs main is empty, do not report "done".** Instead, run targeted tests by feature area to find gaps, add tests for every missing variant, and only report done after new tests are committed and pass.

## Guided wizard — always show auto-configured layouts to the player

Root-cause of a PRODUCT-DEFINITION.md or ROADMAP.md alignment gap (March 2026, PR #125 guest onboarding):
- The onboarding wizard successfully auto-configured the factory layout on the backend via `ConfigureStarterFactory` (PURCHASE → MANUFACTURING → STORAGE → B2BSales) and the shop via `AddStarterShop` (PURCHASE → PUBLIC_SALES).
- But the completion screen (step 5) only showed the factory and shop names — it did NOT show the configured unit layout to the player.
- The PRODUCT-DEFINITION.md and ROADMAP.md explicitly say: "This will set the factory layout for them. Wizard will show them important areas on the screen."
- Fix: updated the `finishOnboarding` GraphQL query to request `units { id unitType gridX gridY level linkRight }` from both factory and salesShop, then added a `factory-layout-panel` with a `unit-chain` visual display showing each unit type with an icon and an arrow between them.

**Rules to prevent recurrence:**
1. **When a wizard step says it will "set" or "configure" something, the wizard must also SHOW what was configured** — not just confirm it happened. "Factory configured and ready to produce" is insufficient; the player needs to see the unit chain.
2. **Read PRODUCT-DEFINITION.md and ROADMAP.md phrases like "Wizard will show them important areas on the screen" as concrete UI requirements**, not just aspirational copy. They specify that the wizard must display the configured layout before the player is sent elsewhere.
3. **After any auto-configuration step (factory setup, shop setup, etc.), add the configured layout to the completion/summary screen.** For building units: show the unit type chain with icons and arrows sorted by gridX position.
4. **GraphQL queries for completion results must request enough data to display what was configured.** If the backend configures units, the mutation result must include `units { id unitType gridX gridY level linkRight }` so the frontend can render the chain.
5. **Add E2E tests that assert the configured unit types are VISIBLE on the completion screen** — `expect(page.locator('[aria-label="Factory layout"] .unit-chain-label', { hasText: 'Manufacturing' })).toBeVisible()` — not just that "factory was set up" text is present.
6. **Add backend tests that request units in the mutation response** and verify the count and types are correct for each supported industry.

## Dynamic salary demand signal — "game currency collected by salaries in past 10 ticks"

Root-cause of a quality gap (April 2026, PR #263 salary-driven public sales):
- The PRODUCT-DEFINITION.md and ROADMAP.md explicitly state: "Quantity sold to public changes every tick with... the game currency collected by salaries in past 10 ticks".
- The first implementation used `BaseSalaryPerManhour` (a static city attribute) as a proxy, which is only a wage *level* indicator — it does not capture whether companies are actually paying wages in the city.
- The PRODUCT-DEFINITION.md and ROADMAP.md require the **actual LedgerEntry LaborCost amounts paid in the city over the past 10 ticks** as the dynamic signal. Static city wage is fine as a baseline, but it must be blended with the real-economy signal.

**Rules to prevent recurrence:**
1. **When the PRODUCT-DEFINITION.md and ROADMAP.md say "game currency collected from X" it always means actual LedgerEntry records**, not a static entity field. Translate "collected from salaries" → query `LedgerEntry.Category == LaborCost` grouped by city for the past N ticks.
2. **Always implement static + dynamic blend:** static = city wage level factor (early-game safety net); dynamic = actual ledger spending (live economic activity). Blend: `0.5 × static + 0.5 × dynamic` when dynamic data exists; pure static when no ledger data yet (neutral baseline, no penalty).
3. **Load the recent salary window in `TickProcessor.BuildContextAsync` as a pre-loaded dictionary** (`RecentSalaryByCity: Dictionary<Guid, decimal>`) — one query for all cities, never N+1. The window is `CurrentTick - GameConstants.RecentSalaryWindowTicks`.
4. **Add `RecentSalaryWindowTicks` and `ExpectedSalaryParticipationRate` constants to `GameConstants`** so the normalisation formula is readable and centrally configured. The participation rate (0.001 = 0.1% of population) converts raw salary totals to a dimensionless [0.5, 2.0] factor relative to the reference wage.
5. **Test the dynamic signal with a seeded-ledger integration test:** create two identical cities, seed LaborCost entries only in one, process one tick, assert the active city sells more units. This directly proves the ROADMAP requirement.
6. **The demand driver panel (`ComputeDemandDrivers` / `GetPublicSalesAnalytics`)** must also reflect the blended factor and indicate whether the description is based on static wages alone or also includes recent spending activity.

## PRODUCT-DEFINITION.md and ROADMAP.md chart history window — "last 100 ticks" means show all returned data

Root-cause of a quality gap (April 2026, PR #279 public sales analytics):
- The PRODUCT-DEFINITION.md and ROADMAP.md say the public sales unit should show "the chart showing revenue earned in each tick in last 100 ticks".
- The backend correctly caps at 100 records via `.Take(100)`.
- The frontend chart templates used `.slice(-30)` — showing only 30 of the 100 returned ticks.
- This was a silent ROADMAP drift that no test caught because all fixture data had fewer than 30 ticks.

**Rules to prevent recurrence:**
1. **When the PRODUCT-DEFINITION.md and ROADMAP.md specify a history window (e.g., "last 100 ticks"), verify both the backend limit AND the frontend slice.** The backend `.Take(N)` and the frontend `.slice(-M)` must be consistent with the PRODUCT-DEFINITION.md and ROADMAP.md window.
2. **Remove frontend `.slice()` when the backend already enforces the correct limit.** If the API returns at most 100 records, the frontend should show all of them (no slice needed).
3. **Add an E2E test that seeds exactly N ticks of history (the PRODUCT-DEFINITION.md and ROADMAP.md window) and asserts bar count equals N.** This test locks in both the backend limit and the frontend rendering of the full window.
4. **Profit/revenue/quantity/price charts must all use the same data window consistently.** If the backend sends 100 revenue ticks, the quantity chart (which uses the same `revenueHistory` array) must also show all 100.

## Price-elasticity demand model — below-base pricing must boost demand, not leave it neutral

Root-cause of a persistent CI failure (April 2026, PR #282 market intelligence panel):
- `PublicSalesPhase_LowerPrice_IncreasesQuantitySold` failed in the full test suite (604/605 pass) but passed when run in isolation.
- Root cause: `ComputePriceIndex` returned 1.0 for BOTH `price = basePrice` AND `price < basePrice`. Both sellers had identical priceIndex, identical competitiveness, and were expected to sell the same amount.
- The test failure was order-dependent because shared-database state (salary/ledger entries from prior tests) slightly altered the saturation calculation for one city vs the other — making identical sellers produce marginally different results that could go either way.
- The test correctly captured the ROADMAP requirement ("price reductions should increase quantity sold") but the implementation didn't fulfil it.

**Fix: extend `ComputePriceIndex` to return > 1.0 for below-base prices:**
```csharp
if (price < basePrice)
{
    var discountFraction = (basePrice - price) / basePrice;
    var boost = 1m + (elasticity * discountFraction);
    return Math.Clamp(boost, 1m, MaxDiscountBoostFactor);  // MaxDiscountBoostFactor = 1.5
}
```
This gives the discounted seller a deterministically higher `competitiveness`, `stockTurnoverCap`, and city demand attractiveness — so it always sells more than the base-price seller regardless of test ordering.

**Rules to prevent recurrence:**
1. **When the PRODUCT-DEFINITION.md and ROADMAP.md say price decreases should increase quantity sold, the pricing model must return priceIndex > 1.0 for below-base prices.** Returning 1.0 (neutral) violates the PRODUCT-DEFINITION.md and ROADMAP.md and makes tests order-dependent.
2. **A test that passes alone but fails in the full suite is a signal that the implementation is non-deterministic**, not that the test is "flaky". Always fix the implementation rather than retrying or suppressing.
3. **When adding a `ComputePriceIndex`-like function, always add an integration test that proves a discounted seller sells MORE than a base-price seller in isolated cities.** If the test passes alone but fails in the full suite, diagnose the shared-state interference before labelling it flaky.
4. **Unit tests for `ComputePriceIndex` must cover both directions**: above-base (penalty, [0,1]) and below-base (boost, (1, MaxDiscountBoostFactor]).

## Trend-aware demand edge cases — always test zero-stock, oversupply, and extreme pricing

Root-cause of a quality gap (April 2026, PR #287):
- The hot/cold trend impact tests were added but only for the happy path (normal stock, base price).
- The product owner asked for edge cases: zero stock, oversupply, extreme pricing.
- These are important because they prove the trend mechanism plays fair with other game rules (stock limits, saturation, price elasticity).

**Rules to prevent recurrence:**
1. **For any demand multiplier feature (trend, salary, brand), add tests for:** (a) zero-stock → demand boost cannot create sales from nothing, (b) oversupply → demand depression stacks with other penalties, (c) extreme markup → price elasticity overrides demand boost.
2. **Three integration tests per demand signal are the minimum:** hot-vs-neutral, cold-vs-neutral, and at least one edge case proving the signal does not violate another game rule.
3. **The formula: `signal_gap > 2 × random_amplitude` is required for deterministic two-city tests.** For TrendMax=1.5 vs TrendNeutral=1.0 with amplitude=0.08: gap=0.5 > 0.16 ✓. Document this calculation in the test comment.

## Stock exchange test coverage quality — all trading scenarios must be verified

Root-cause of a quality gap (April 2026, PR #301 stock exchange):
- The branch diff vs main was empty. The agent confirmed all 633 E2E tests passed and reported "done" without adding any new tests.
- Existing tests lacked: bid/ask spread validation, public float decrease verification, company shareholder dividend coverage, and portfolio market value assertions.
- The stored memory said "675 tests pass" (from a different branch that hadn't merged), while the actual test count was 672. This discrepancy was not investigated.

**Rules to prevent recurrence:**
1. **For the stock exchange feature, the minimum test coverage must include all of:**
   - `StockExchangeListings_BidAskSpreadIsOnePercentOfSharePrice` — bid = sharePrice × 0.99, ask = sharePrice × 1.01
   - `StockExchangeListings_PublicFloatDecreasesAfterBuyShares` — float decreases by exactly the purchased share count
  - `DividendPhase_PaysCompanyShareholderAndRecordsDividendPayment` — company-held shares receive dividends in the company settlement bank account
   - `PersonAccount_ReturnsPortfolioWithShareholdingMarketValues` — personAccount query returns marketValue = shareCount × sharePrice
2. **E2E coverage must include portfolio and dividend sections:** portfolio shows owned shares with quantity + market value; empty state visible when player has no personal shareholdings; dividend history shows company name, game year, per-share amount, and total.
3. **When a stored memory says a higher test count than local, verify the actual count before trusting the memory.** Run `dotnet test projects/Api.Tests` and compare; if counts differ, the memory reflects a different branch state.
4. **CI Docker failures (`Username and password required`) are infrastructure credential issues, NOT code failures.** Always distinguish between infrastructure CI failures and code test failures before reporting. Never change code to work around a Docker credential failure.
5. **For portfolio empty state E2E tests, do NOT include a `company-home` shareholding in `state.shareholdings`.** A player who owns shares in their own company will see those shares in the portfolio. Only add a shareholding entry if you explicitly want the player to have shares.

## Personal tax reserve — always implement the full lifecycle, not just accumulation

Root-cause of a product-critical quality failure (April 2026, PR #4):
- The `PersonalTaxReserve` was implemented as grow-only: `SellShares` accumulated the reserve but no code path ever reduced it.
- The product copy and PRODUCT-DEFINITION.md and ROADMAP.md both said "will be settled at the tax year-end", but no settlement code existed.
- Repeated personal share sales could permanently trap a player's liquidity — once the spendable balance in the player's personal settlement bank account was fully reserved for tax, `BuyShares` would always reject with `INSUFFICIENT_PERSONAL_FUNDS` and the player was soft-locked forever.
- Additionally, the `BuyShares_PersonAccount_CannotUseTaxReservedCash` test had an escape hatch: it accepted both `INSUFFICIENT_PERSONAL_FUNDS` **and** `INSUFFICIENT_PUBLIC_FLOAT` as passing outcomes, meaning the test could pass even if the spendable-balance check was entirely removed.

**Rules to prevent recurrence:**
1. **Every financial reserve, block, or holdback must have a complete lifecycle: accumulation AND release/settlement.** Before closing a PR that introduces any `Reserve`, `Block`, or `Hold` field, verify there is code that clears it under the defined business condition.
2. **For personal stock-sale tax: settlement runs in `TaxPhase` at each tax year-end (`gs.CurrentTick % gs.TaxCycleTicks == 0`).** The settled amount must be debited from the person's settlement bank account and the reserve then zeroed. If a legacy `PersonalCash` field still exists during the migration, treat it only as a temporary proxy for bank-account balance and plan its removal.
3. **When testing that a reserved balance blocks a purchase, ensure public float cannot be the failure reason.** Seed the target company with a large enough float (e.g., 99,000 free-float shares) and compute the exact share count that costs between the spendable bank-account balance and the gross trade cost. Assert exactly `INSUFFICIENT_PERSONAL_FUNDS`, never accept `INSUFFICIENT_PUBLIC_FLOAT` as an allowed outcome in the same test.
4. **Query `personAccount { availableCash }` directly rather than recomputing spendable balance client-side** when verifying the purchase constraint in tests. Treat `availableCash` as a legacy GraphQL field name for spendable settlement balance until the contract is renamed.
5. **For year-end settlement tests, always use an isolated factory with `TaxCycleTicks = 2`** so the test can trigger year-end by processing a single tick without advancing 8,760 ticks.

## PublicSalesPhase demand-differentiation tests — unit capacity must not be the binding factor

Root-cause of a quality failure (April 2026, PR brand-quality):
- `PublicSalesPhase_HigherBrandQuality_IncreasesCompetitiveness` was marked "Known gap" in the PR description because both sellers sold exactly the same amount after one tick.
- Root cause: both sales units had `Level = 1`. `SalesCapacity(level=1) = 20` — so each seller's individual capacity was exactly 20 units/tick.
- The real city demand (Bratislava pop 475,000 × 0.001 × salaryFactor ≈ 427 units/tick) far exceeded the capacity cap. Both sellers hit their 20-unit ceiling regardless of brand competitiveness.
- The PR was pushed with the test noted as failing rather than diagnosing and fixing it.

**Rules to prevent recurrence:**
1. **Any test that verifies market-share splitting (brand, price, quality, trend) must use high-level sales units so demand — not capacity — is the binding constraint.** Use `Level = 3` (capacity = 100/tick) or higher when the test city has moderate population.
2. **For deterministic market-share split tests, use a small custom test city** (e.g., `Population = 50_000`) so `effectiveCityDemand ≈ 14 units/tick` is safely below the unit capacity. Add the city inline in the test: `db.Cities.Add(new City { ..., Population = 50_000 })`.
3. **The formula to check capacity vs demand:** `SalesCapacity(level)` is from `GameConstants.cs`. For a city with population `P`, `effectiveCityDemand ≈ P × 0.001 × salaryFactor × marketDemandFactor`. If `effectiveCityDemand / numSellers ≥ SalesCapacity(level)` the test will be capacity-capped and market share differences are invisible.
4. **When a test fails because both sellers sell identical amounts, always investigate the binding factor:** is it unit capacity (`remainingCapacity`), stock turnover cap (`stockTurnoverCap`), or actual demand? Adding debug output or checking the exact values from `SalesCapacity` is faster than guessing.
5. **Never push a PR with a "Known gap: test still fails" note.** The gap must be fixed before pushing.

## MarketingPhase early-return bug pattern — decay must not be skipped when no shops exist

Root-cause of a quality failure (April 2026, PR brand-quality):
- `DecayMarketingQuality` was placed AFTER `if (!context.BuildingsByType.TryGetValue(SalesShop)) return Task.CompletedTask`. When the test database had no SalesShop buildings, the method returned early and decay never ran.
- The test `MarketingPhase_BrandQualityDecayIsBoundedAboveZero` created a company with only a brand and no buildings — so decay was never applied and the value remained 0.5 after 200 ticks.

**Fix applied:** Move the early return inside a conditional block so `DecayMarketingQuality(context)` always runs:
```csharp
if (context.BuildingsByType.TryGetValue(BuildingType.SalesShop, out var shops))
{
    foreach (var building in shops) { ... process marketing units ... }
}
// Decay always runs — even when no shops exist.
DecayMarketingQuality(context);
```

**Rule:** Any phase-level operation that should run unconditionally (decay, expiry, interest accrual) must be placed OUTSIDE any early-return or conditional block. Only skip the unconditional operation if the game design explicitly requires it to be conditional.

## Collateral hardening follow-up — race outcomes and lock-copy assertions must match runtime behavior

Root-cause of repeated CI failures (May 2026, PR #379 collateral hardening):
- A concurrency test (`AcceptBuildingOffer_ConcurrentRequests_OneSucceedsAndOneConflicts`) assumed the losing request always returns `OFFER_VERSION_CONFLICT`.
- After commit-time hardening, the losing path can also legitimately fail as `BUILDING_NOT_FOR_SALE` or `OFFER_NOT_FOUND` depending on interleaving, while still preserving the core invariant (exactly one successful acceptance).
- Two Playwright assertions used stale lock text assumptions (`Collateral Locked` badge and `Sale cannot be cancelled`) without aligning fixtures/copy to the updated collateral-lock UX.

**Rules to prevent recurrence:**
1. **For backend race-condition tests, assert invariants first (exactly one success, final owner/state, audit log), then allow the expected set of loser error codes when multiple commit-time checks can race.** Do not overfit to a single code when equivalent safety outcomes are valid.
2. **When a frontend lock state is now server-sourced (`building.isCollateralized`), E2E fixtures must explicitly seed that field when asserting lock badges.** Loan fixtures alone are not always sufficient to render badge-only UI branches.
3. **For sell/cancel-lock UX, assert the exact i18n key currently rendered by the view (`cancelSaleLockedTooltip` for unpaid default/overdue lock, `collateralLockedTooltip` for generic collateral lock).** Do not keep legacy text expectations after copy/UX split.
4. **When CI reports one backend race test and one lock-copy E2E failure together, triage both as assertion-drift first, not implementation regressions, after confirming core ownership/collateral invariants still hold.**

## Catalog image fallback precedence — keep resource URL contract covered

Root-cause of quality drift risk (May 2026, PR #499 follow-up):
- Coverage initially verified only unknown-slug fallback and mapped-slug existence, but did not lock the resource-specific precedence contract.
- `getResourceCatalogImageUrl(slug, existingImageUrl)` intentionally uses `mapped slug image` first, then `existingImageUrl`, then global fallback.

Rules to prevent recurrence:
1. **When changing `productImages.ts`, keep explicit unit coverage for resource precedence order:** mapped slug URL > existing backend `imageUrl` > fallback image.
2. **Unknown resource slugs with a non-null existing image must return that existing image**, not the global fallback.
3. **Known mapped resource slugs must ignore existing image overrides** and return the centralized catalog mapping.

## Catalog asset semantics — product images must match the actual product

Root-cause of a quality failure (May 2026, PR #499 follow-up):
- The PR shipped dozens of `.webp` catalog assets whose visuals were unrelated to the slug they represented (for example medicine files showing landscapes and `assembly-pallet.webp` showing birds).
- The code/tests only proved mapping completeness and fallback behavior; they did not prove the human review step that the artwork itself matched the actual resource or product.

Rules to prevent recurrence:
1. **For catalog-asset PRs, manually review the generated image files against their slugs before pushing.** A valid mapping is not enough if `wooden-bed.webp` or `wooden-bed.svg` does not visibly depict a bed.
2. **Use subject-matching visuals only.** Product and resource assets must show the actual object/material (for example bed, chair, pill bottle, wafer, pallet), not generic scenery or unrelated stock imagery.
3. **Keep a one-file-per-slug contract and cover it with tests.** Seeded slug URLs should resolve to their own `<slug>` asset so reviewers can audit the mapping directly.
4. **Include fresh UI proof for image-only changes that shows the corrected assets rendered in the product/resource UI, not just the raw files.**
5. **When a review comment names specific bad asset slugs, add an explicit regression test for those exact slugs** in addition to broad loop coverage. A generic “all seeded slugs map” test is not enough to prove the reported regressions were addressed.
6. **For repeated catalog-image follow-up comments, add net-new helper coverage for the named slugs as well** (for example proving they stay in `PRODUCT_IMAGE_SLUGS`, are not misclassified as resources, and still resolve via `hasProductCatalogImage`). Do not reply with CI-status context alone.
7. **For named product-slug regressions, also add the inverse helper assertion**: `hasResourceCatalogImage(slug) === false`, while the generic slug resolver still returns the same slug asset (`getResourceCatalogImageUrl(slug, null) === getProductCatalogImageUrl(slug)`). This guards classification without mis-stating the shared slug-resolution contract.
8. **Catalog images must not contain embedded visible text.** The game is localized, so English labels inside artwork are a product bug. If photorealistic source images are not efficient to obtain and verify, use textless SVG illustrations and add a unit test that rejects `<text>`, `<textPath>`, and `<title>` elements in catalog SVGs.
9. **When changing catalog asset formats, assert the asset directory itself matches the new contract.** Add a unit test that no legacy-extension files remain (for example `.webp` after an SVG migration) and that the directory contains exactly one mapped asset per seeded slug plus the fallback asset. Also account for Vite inlining SVG imports as `data:image/svg+xml` in unit tests instead of assuming every resolved URL contains `.svg`.
10. **Keep catalog slug lists unique and disjoint.** Add or maintain a regression test proving `RESOURCE_IMAGE_SLUGS` and `PRODUCT_IMAGE_SLUGS` have no duplicates and no overlap, so a product slug cannot silently become resource-classified or share an ambiguous asset contract.
11. **Keep the fallback asset reserved outside product/resource slug lists.** Add or maintain a regression test proving `fallback` is not present in either catalog slug list and is not reported as a dedicated product or resource image.
12. **Keep the fallback URL distinct from every dedicated catalog image URL.** Add or maintain a regression test that includes the fallback URL in the image-URL uniqueness check so no seeded slug can accidentally reuse fallback artwork while still passing slug-list tests.
13. **Keep SVG source artwork unique per seeded slug.** Add or maintain a regression test that reads the catalog SVG files and proves every seeded product/resource source differs from every other seeded source and from `fallback.svg`; URL uniqueness alone does not prove artwork uniqueness.
14. **Keep catalog SVGs vector-only.** Add or maintain a regression test that rejects `<image>` and `<foreignObject>` elements so follow-up edits cannot silently reintroduce rasterized or HTML-backed artwork into the localized catalog asset set.

## Building grid fill-threshold regression — boundary assertions must match product-definition buckets

Root-cause of a CI failure (May 2026, PR #541 unit-grid visuals):
- The building-grid fill buckets were intentionally changed to product-definition thresholds: `low < 75%`, `medium 75%–90%`, `high > 90%`.
- An E2E assertion in `building-detail.spec.ts` still expected a `75%` mining cell to render `data-fill="high"`, which contradicts the new threshold contract.
- CI failed with `element(s) not found` on `.cell-capacity-fill[data-fill="high"]` for a `75/100` tile.

**Rules to prevent recurrence:**
1. **Whenever fill-bucket thresholds change, update all boundary E2E assertions in the same PR** (`75%` must assert `medium`; only values `>90%` assert `high`).
2. **For boundary tests, assert both positive and negative conditions** (for example `75%` is `medium` and NOT `high`) to prevent silent threshold drift.
3. **When CI reports a single failing E2E selector after a threshold refactor, treat it as expectation drift first** and compare the selector against the canonical helper (`getFillBucket`) before changing UI logic.

## Bank deposits (decided 2026-12, #751, #752)

- A customer deposit is money a company lends to a bank. Money enters and leaves it only by a transfer or withdrawal that also moves the bank's cash and deposit total (#754).
- Interest is paid each tick into the depositor's ordinary account, never added to the deposit, so the bank pays it once.
- People have wallets, not deposits. Personal deposits from earlier versions are moved to the wallet and closed at startup.
- Normal payments and income skip customer deposits (`CompanyBankingService` candidate accounts).
- A charge the company cannot avoid (wages and energy, loan instalments, taxes, merger tax, contract penalties) first makes a real withdrawal (`CustomerDeposits`), in the players' favour: parked money prevents suspension or default but cannot dodge the charge.
- A supply-contract early cancellation fee is a choice too: it is refused when ordinary accounts cannot pay it, and deposits stay (#793).
- Founding a company is one at a time, so repeated requests make one company (#793).
- `createCompany` founds only a first company: its 1,000,000 EUR grant is given once per player, further companies go through `startAdditionalCompany` with its conditions, and a player who lost every company founds again with what their wallet can spend, up to the 200,000 USD founder contribution. Once per account a smaller wallet is topped up to 50,000 USD, so a first loss of everything is never final and no company starts empty. After that the 50,000 USD must come from the wallet.
- Media campaigns are a choice, not an unavoidable charge: they pause when the funding account is short and never draw on deposits.
- A bank's own base capital is not a customer deposit: it stays the owner's last-resort money.
- Deposits filled by transfers before transfers moved the bank's cash are honoured.
- Rent arrives in the account that pays a property's maintenance, so a deposit is drawn on only when the company's ordinary accounts and this tick's rent cannot meet the maintenance, and then only for accounts that would end short (#785, #787).
- A merger cancels the absorbed company's open dividend vote and returns the reserve before the settlement tax; rows the merger books are filed under the successor, earlier history of the absorbed company is removed with it (#800). The settlement tax is `MERGER_TAX`, which is in no profit figure of the successor. An absorbed company's vote on a third company's open dividend proposal passes to the successor, covering all shares it then holds, unless the successor has already voted, in which case both stand. The company ledger converts balances to the company's currency and per-building figures to the building's.
- Every notification is created with a `NotificationText` (translation key, English fallback, arguments). Its texts live in `projects/frontend/src/i18n/locales/serverNotifications/`, and `serverNotifications.test.ts` fails when a key or an argument is missing (#798).
- A demolished or foreclosed building takes no part in the tick; a demolished bank still does, because loans and deposits refer to it (#787). A ruin is worth nothing in company value; supply contracts it sourced end without a penalty, its sell orders are cancelled, and goods already in transit from it still arrive (goods a destination refuses have no unit to return to and are lost). Nothing can be traded into or out of it. A campaign booked with a demolished media house is paused, costs nothing and its advertisers are told. A ruin cannot be listed for sale or bought. A bank can be demolished only once nobody else has money in it, its loans are repaid and it owes the central bank nothing.
- Demolition and foreclosure close pending purchase offers and return the buyer's money, and drop a queued layout change without charging it; a unit upgrade already paid for is not refunded. A ruin takes no configuration or upgrade. The former owner of a foreclosed bank can take out the base capital except the part that still backs other customers' deposits and central bank debt, so a small deposit cannot hold all of it (#791). Foreclosure pays every customer deposit back into the depositor's ordinary account, the central bank lending what the bank's cash does not cover (#796). The debt of a ruin accrues interest but does not raise the central bank rate for other banks.
- Loan instalments may go to the bank's base capital when the lender has no other account in the currency: loans are paid out of it too, and it stays spendable (#787).
- A company with a deposit gets an ordinary account in that currency back only when income could need it: it has a building in that currency, or no ordinary account at all. Otherwise a closed account stays closed until something is paid in that currency; deposit interest counts, and opens it again (#785).

## Own-bank withdrawals (decided 2026-12, #804)

- A charge in one currency that forces a withdrawal from the company's own bank converts its idle currencies first (1% forex fee, cheaper than central bank interest). Idle means the company has no building, open loan or open supply contract (as buyer) in that currency: money a later charge may need is never converted. Nothing is converted while one of its buildings is in a currency it has no account in, as that building pays from any account.
- A shortfall under 10 USD, or an overdrawn currency, is borrowed as before.
- Charges counted across currencies (tax, merger tax) do not convert: the other currencies were already counted as available.

## Companies with several currencies (decided 2026-12)

- Currencies are never added up one to one (`CompanyMoney`). Income, income tax and dividends are totalled in USD at the exchange rate, without a fee; each account pays or receives in its own currency and gets its own statement row.
- Dividend amounts are USD, the currency personal money is kept in. A rejected vote returns to each account exactly what it reserved.
- A merger taxes only the running game year; earlier years were settled when they ended.

## Profit figures (decided 2026-12, #758)

- Statement, yearly history and tax use the same functions in `LedgerCalculator` (`ComputeNetIncome`, `ComputeTaxableIncome`). Add a new income or cost category there, never in one view only.
- Loan penalties are a cost when paid (not when added to the debt) and are tax-deductible. A foreclosure splits what it recovers into principal and penalty, penalty first.
- `Dividend` rows are not operating profit in either direction (additional company, city unlocks, rankings): payouts are no cost, released vote reserves and passing money between companies are no income.
- Deposit interest rows that name a deposit account (before #754) are income but moved no cash; the cash flow counts that money when it is withdrawn.

## Statement rows (decided 2026-12, #760)

- Every movement of a company account has a row on that account when the money moves, including the cash a buy limit order sets aside and gets back (`STOCK_ORDER_RESERVE`, a money movement, never profit).
- Rows filed on the wrong account before #732 stay as they are: which account really paid was never recorded, and balances were always right. The same goes for the base capital of banks placed before #760.
- A statement filtered by tick still counts the running balance back from today, over the rows after the filter too.

## Statement totals (decided 2026-12, #802)

- The categories behind each statement line are lists in `LedgerCalculator`, shared by the totals and the drill-down. A new `LedgerCategory` must join one (a test checks).
- `SPOILAGE_LOSS` and `DISCARDED_RESOURCES` are not counted: no money moves and the goods were expensed when bought.
- Building and city figures leave out `BuildingInvestmentCategories` (purchase, construction, upgrades, sale) on both sides. Installing units writes a `CONSTRUCTION_COST` row.
- Taxable income was deliberately left as it was, so no player pays more tax without a decision.
- A description starting `LedgerEntry.InternalSalePrefix` marks a sale between a company's own buildings, which the city report does not count.

## Sales between companies (decided 2026-12, #762)

- A `GOODS_SALE` row (bought by another company through its purchasing unit) is the seller's revenue: taxed, operating profit, in building and city figures. The buyer deducts the same money.
- It keeps its own category, so the admin public-sales figure stays public sales only.

## Bank currency cover (decided 2026-12, #764)

- Before borrowing for deposit interest, central bank interest or a withdrawal, a bank converts its company's ordinary accounts in other currencies (`BankCurrencyCover`): exchange rate with the usual 1% forex fee (no free exchange through deposits), only what is short, before touching base capital, never a deposit. Repaying central bank principal never converts: it would drain the cash the company runs its businesses abroad with.
- A purge covers what customers are owed in one currency from the owner's cash in others before anything is lost.

## Tax reserve and founder funding (decided 2026-12, #766)

- Money reserved for tax is never available to spend. Starter funding before the first company comes on top of the reserve, so a player with a reserve can still found it.

## Share trade settlement (decided 2026-12, #770)

- A share trade never books its USD amount on another currency or on a bank deposit. Without a chosen account a company pays from its fullest ordinary USD account or the trade is refused; nothing is converted silently.
- Orders still resting on a deposit are cancelled the next time that company's order book has a match; the reserved cash goes back to the deposit and the owner is notified.

## Limit order price (decided 2026-12, #772)

- A match trades at the limit of the order that was placed first, so the arriving order gets the better of the two prices; what a buyer reserved above it is returned.

## Base capital repair (decided 2026-12, #776)

- A startup repair returns what a bank paid above its city requirement (the flat 10,000,000 in GBP). It only touches capital that still is exactly the flat amount.
- A bank that paid less than the requirement keeps its capital: the owner paid the asked price.
- A bought bank is never closed: the buyer paid for a running bank.
- A bank opened with no capital at all takes no new business until the owner pays it. Deposits, interest, loan repayments and central-bank debt carry on, and the owner can still change the deposit rate.
- PLN has no scaled requirement and stays at 10,000,000, in the players' favour.

## Buying a bank lot (decided 2026-12, #778)

- purchaseLot of a bank also pays the base capital and opens it. If one company account cannot pay both, nothing is bought, so money never ends up in a bank that cannot open.
- Screens compare prices with the largest single account: the server charges one account.

## Deposit interest and totals (decided 2026-12, #780)

- Per-tick deposit and central-bank interest is paid in whole cents so that the running total is exact while balance and rate stay the same (BankInterestPhase.CentsForTick).
- A rate change applies to every open deposit, empty ones too, and money added to a deposit earns the current rate.
- On startup bank deposit totals are recounted from open accounts, and interest that was both paid from a bank and added to a deposit is returned to the bank for what is still on open deposits; the depositor keeps it. Charges from before #717 were filed elsewhere and are not traced.

## Actions wait for the tick (decided 2026-12, #782)

- A GraphQL mutation waits while a tick is processed (`TickGate`); mutations still run alongside each other and queries are never held up. A player waits a few seconds rather than having the action accepted and the money spent twice.
- A new writer of balances, loans, buildings or lots outside GraphQL (REST endpoint, hosted service) must take `TickGate.EnterActionAsync` too.
- Mutations that only forward to the master server are listed in `TickGateRequestMiddleware` and skip the gate; every master administration and news call has a 10 s limit (an access lookup made under the gate 3 s; publishing outside the gate 60 s).
- A mutation that waited more than 30 s for a tick is refused (`TICK_BUSY`) before it changes anything.
- Mutations are refused over a WebSocket, which is for subscriptions only.
- At most 128 actions wait for a tick (8 per player, 64 per address without a session); calls from the master that carry the registration key are not counted; more are refused as `TICK_BUSY`. A request mixing a master-only mutation with another is refused.
- Accepted limit: a gate wait past the 60 s execution timeout cancels the request, calls from the master included. A tick that long is a fault in itself.

- NPC financiers buy a bank lot only when the paying account covers the lot and the base capital, and open the bank in the same tick; a financier with no building takes one sales shop on a lot no bank could use and then saves up, so bank lots stay free for players (#810).

- Building money stays in the city's currency: `DepositorAccountPhase` opens the missing account at the start of the tick. A new account is empty and nothing is charged one to one from another currency: a building with units is suspended for funds until the player converts money, and property maintenance overdraws the account until rent or a conversion covers it. A bank's base capital serves as its account (#816).

## What a company is worth (decided 2026-12, #822)

- Building values and item prices are catalogue figures in EUR, land is in its city's currency, an account is in its own. `CompanyValuation` converts each part before they are added up.
- A company's own currency is that of its buildings' city, EUR when they differ. The ledger, drill-downs and dashboard cash use it; share prices, leaderboards, admin totals and the income-tax overhead comparison use one common currency (USD or EUR).
- Company leaderboards count cash, buildings and stock, not land.
