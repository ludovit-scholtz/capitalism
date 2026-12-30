# Backend (.NET, EF Core, GraphQL)

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/backend.md`) and read only the sections you need.

## GraphQL integration
- All frontend data fetching uses GraphQL queries and mutations via `gqlRequest()` from `src/lib/graphql.ts`.
- Frontend types in `src/types/index.ts` are synced with backend entity models.
- Player roles: `PLAYER`, `ADMIN`.
- Key GraphQL operations:
  - **Queries**: `me`, `cities`, `city(id)`, `resourceTypes`, `productTypes(industry?)`, `rankings`, `myCompanies`, `gameState`, `starterIndustries`, `gameNewsFeed`, `gameAdminSession`, `gameAdminDashboard`
  - **Mutations**: `register(input)`, `login(input)`, `createCompany(input)`, `placeBuilding(input)`, `completeOnboarding(input)`, `startOnboardingCompany(input)`, `finishOnboarding(input)`, `purchaseLot(input)`, `markGameNewsRead(input)`, `upsertGameNewsEntry(input)`, `startAdminImpersonation(input)`, `stopAdminImpersonation`, `setPlayerInvisibleInChat(input)`, `setLocalGameAdminRole(input)`, `assignGlobalGameAdminRole(input)`, `removeGlobalGameAdminRole(input)`
- Authentication is dual-mode: native GraphQL login/register and external Biatec OIDC redirect login. OIDC callback route is `/auth/callback`.
- The staged onboarding flow now uses `startOnboardingCompany` to create the first company and purchase the first factory lot, then `finishOnboarding` to select the starter product, purchase the first sales shop lot, configure both buildings, and complete onboarding.
- Master-server GraphQL operations are `gameServers` and `registerGameServer(input)`.

## Server-controlled game state
- Never trust client-provided values for derived or economy-sensitive fields. Activation ticks, upgrade durations, ownership, IDs, server timestamps, levels, prices, balances, and similar progression state must be computed or validated on the backend.
- GraphQL input types should expose only player-editable fields. For building configuration flows, the client may submit layout choices and link booleans, but the backend must own pending-upgrade state such as `appliesAtTick`, `totalTicksRequired`, `isChanged`, and any queued configuration metadata.
- When adding or changing frontend types, distinguish clearly between active state and pending/planned state. Do not let the UI mutate live building state directly when the game rules require a queued upgrade.
- If a field could be abused to bypass ticks, ownership checks, prices, cooldowns, or other game rules, keep it server-controlled and cover the rule with backend tests.

## Backend testing
- Integration tests in `Api.Tests/GraphQlIntegrationTests.cs` use `WebApplicationFactory` with a unique inmemory or postgresql database per test factory instance.
- Test factory in `Api.Tests/Infrastructure/ApiWebApplicationFactory.cs`.
- Tests cover: health check, auth (register, login, duplicate email, wrong password), game data queries, company management, building placement, onboarding flow, rankings.
- Run with: `dotnet test projects/Api.Tests`
- `Api.Tests` now has archived backend tests that are excluded from default runs to keep the suite fast.
- Archived tests are compiled only with `RUN_ARCHIVE_TEST=true`, and **they no longer compile** (syntax errors, checked 2026-12-23). They give no coverage: write new characterization tests instead of relying on them.
- Visual Studio archived profile: select `projects/Api.Tests/Api.Tests.Archive.runsettings` in Test > Configure Run Settings to include archived tests in the run.
- Keep core functionality tests in non-archived files so default backend validation remains fast and stable.

## Backend documentation
- `Api/docs/game-data-model.md` — Entity relationship diagram, field descriptions, seed data.
- `Api/docs/graphql-api.md` — Full API reference with all queries, mutations, input types, and error codes.

## HotChocolate v16 notes
- Non-nullable input fields must be explicitly provided in GraphQL variables even if the C# class has a default.
- Enum values use SCREAMING_SNAKE_CASE strings (e.g., `"FURNITURE"`, `"IN_PERSON"`).
- JWT authentication is configured via `[Authorize]` attribute on mutations.

## Backend integration test data quality — unit link flags
- **Every active link flag in test `StoreBuildingConfiguration` inputs must point to an occupied cell in the same submitted unit list.** The server validates this and returns `LINK_TARGET_MISSING` otherwise. A flag `linkRight=true` on a unit at `gridX=1` requires a unit at `gridX=2` in the same input array.
- **Link flags pointing outside the 4×4 grid are rejected with `LINK_OUT_OF_BOUNDS`.** Example: `linkRight=true` on a unit at `gridX=3` (max column) is always invalid.
- **Links are directional and asymmetric.** Setting `linkRight=true` on unit A does NOT require `linkLeft=true` on unit B. The engine treats each flag independently (source pushes resources in that direction). Test data can be asymmetric by design.
- Root-cause of quality failure (March 2026, PR #40): test data for `StoreBuildingConfiguration_ExpiredProCanKeepExistingLockedProductInPlace` had `linkRight=true` on a MANUFACTURING unit at x=1 with no unit at x=2 — the new validation correctly rejected it, causing CI failure. Fix: remove the orphan link flag from the test data.

## EF Core Cartesian explosion — always use AsSplitQuery for multiple collection Includes

Root-cause of a CI failure (April 2026, PR #233 public-sales analytics):
- `TickProcessor.BuildContextAsync` loaded buildings with three collection Includes:
  `.Include(b => b.Units).Include(b => b.PendingConfiguration).ThenInclude(p => p.Units).Include(b => b.PendingConfiguration).ThenInclude(p => p.Removals)`
- Without `AsSplitQuery()`, EF Core generates a single SQL with Cartesian product: `BuildingUnits × PlanUnits × PlanRemovals`. Each `BuildingUnit` appears multiple times in the result.
- EF Core's identity map *should* deduplicate, but fails in certain inmemory or postgresql + multiple-collection-Include combinations. The navigation property `b.Units` received duplicate entries (same `(GridX, GridY)` position) at runtime.
- The same issue in `BuildingConfigurationService.ApplyDuePlansAsync`: `plan.Building.Units` could appear empty or duplicated, causing `ApplyDuePlansAsync` to insert **new** `BuildingUnit` rows at positions already occupied, corrupting the database state for all subsequent tick engine calls.
- CI failures were ordering-dependent: tests that called `StoreBuildingConfiguration` (leaving a pending plan) caused the Cartesian explosion in any later test that called `ProcessTicksAsync`. Locally, test ordering happened to avoid this; CI ordering exposed it consistently.

**Rules to prevent recurrence:**
1. **Any EF Core query with two or more `Include`/`ThenInclude` paths that each traverse a collection navigation property MUST use `.AsSplitQuery()`.** EF Core warns about Cartesian explosion for a reason — the warning should be treated as a required fix, not an advisory.
2. **The canonical pattern for multi-collection loading:**
   ```csharp
   var buildings = await db.Buildings
       .Include(b => b.Units)
       .Include(b => b.PendingConfiguration)!.ThenInclude(p => p!.Units)
       .Include(b => b.PendingConfiguration)!.ThenInclude(p => p!.Removals)
       .AsSplitQuery()
       .ToListAsync(ct);
   ```
3. **After applying `AsSplitQuery()`, the query is split into separate round-trips per Include path.** This avoids the Cartesian product and guarantees navigation collections are populated correctly.
4. **CI ordering vs local ordering is not deterministic.** If tests share a database (via `IClassFixture`), any test that creates an entity with pending child collections (e.g., `BuildingConfigurationPlan`) but does NOT apply/delete it leaves state that can corrupt subsequent tests. Both the query fix (`AsSplitQuery`) AND the test isolation matter.
5. **When CI fails with "An item with the same key has already been added" in a `ToDictionary` on a navigation collection, immediately suspect a Cartesian explosion in an EF Core Include chain.** Add `AsSplitQuery()` and re-run; do not try to work around with `DistinctBy` as that would hide the underlying data corruption.

## Migration repair vs pending Postgres migrations — never pre-create the next column

Root-cause of a startup failure (April 2026, `ContentBudgetPerTick` duplicate-column crash):
- `AppDbInitializer.RepairKnownLegacySchemaDriftAsync()` added `Buildings.ContentBudgetPerTick` before `MigrateAsync()` ran.
- The database already had `__EFMigrationsHistory`, so this was a normal migrated PostgreSQL database with one legitimate pending migration: `20260421070000_AddMediaHouseContentBudgetPerTick`.
- Startup then reached `MigrateAsync()`, EF replayed the pending migration, and PostgreSQL correctly failed with `42701: column "ContentBudgetPerTick" of relation "Buildings" already exists`.
- The deeper issue was not the migration itself; it was schema-repair logic stealing work from a still-pending PostgreSQL-native migration.

**Rules to prevent recurrence:**
1. **Treat schema repair and pending migrations as mutually exclusive on normal PostgreSQL databases.** If `__EFMigrationsHistory` exists and a migration is pending, repair MUST skip artifacts owned by that migration unless it is part of the explicitly hydrated legacy SQLite tail.
2. **Keep the legacy auto-hydration list explicit and narrow.** Only migrations that startup intentionally repairs and then marks as applied may bypass the pending-migration guard. New PostgreSQL-native migrations must run through `MigrateAsync()`.
3. **When adding a new repair block in `AppDbInitializer.SchemaCompatibility.cs`, wire it to the owning migration ID in code.** The repair decision must be migration-aware, not just table/column-aware.
4. **Add a regression test for the decision logic itself**: pending new PostgreSQL migration => `ShouldRepairSchemaArtifact(...) == false`; pending legacy hydrated migration => `true`.
5. **If you see PostgreSQL duplicate-artifact startup errors (`42701` duplicate column, `42P07` relation already exists) immediately inspect whether startup repair created the artifact before `MigrateAsync()`.** Fix the repair guard first; do not paper over it by swallowing migration failures.
6. **Recovery path when a database is already in the broken state** (column pre-created, migration still pending in `__EFMigrationsHistory`): make the `Up()` migration idempotent by replacing `migrationBuilder.AddColumn<T>(...)` with `migrationBuilder.Sql("ALTER TABLE ... ADD COLUMN IF NOT EXISTS ...")`. This is safe because `IF NOT EXISTS` is a no-op when the column already exists, so the migration can be applied without error and the history row is recorded, unblocking future migrations. Add a regression test in `DatabaseMigrationBootstrapTests` that simulates the broken state (column added manually, migration still pending) and asserts `InitializeAsync()` succeeds and the column survives.

## EF migration metadata — hand-written migrations are invisible

Root-cause of a startup failure (April 2026, `FuelPriceIndex` missing-column crash):
- `City.FuelPriceIndex` was added to the C# model and seed data, but the migration file `20260428010000_AddCityFuelPriceIndex.cs` was hand-written without a generated `.Designer.cs`, `[Migration]`, or `[DbContext]` metadata.
- EF Core discovers migrations from compiled migration metadata, not from filenames in `Data/Migrations`. Because the file lacked metadata, `MigrateAsync()` never applied it and startup later failed with `42703: column "FuelPriceIndex" of relation "Cities" does not exist`.
- The same metadata-less pattern existed in several manually-created repair/feature migrations. Those obsolete invisible files were consolidated into a generated PostgreSQL migration: `20260429095149_RepairMissingManualMigrationArtifacts`.
- Clean Docker Compose PostgreSQL proved the fix: `game1` recorded the repair migration in `__EFMigrationsHistory`, `Cities.FuelPriceIndex` existed, and the tick engine processed ticks successfully.

**Rules to prevent recurrence:**
1. **Never add a migration by creating only a timestamped `.cs` file.** Use `projects/Api/scripts/New-AppMigration.ps1 -Name <MigrationName>` so EF generates the migration class, designer metadata, and model snapshot together.
2. **Custom SQL belongs inside a generated migration.** Scaffold first, then replace or augment the generated `Up()`/`Down()` body with idempotent PostgreSQL SQL where necessary.
3. **After adding or cleaning migrations, verify EF discovery explicitly:** run `dotnet ef migrations list --configuration Release --no-build` from `projects/Api` and confirm the new migration appears.
4. **Keep `DatabaseMigrationBootstrapTests.AllMigrationClasses_HaveEfMetadata` green.** Any migration class missing `[Migration]` or `[DbContext]` metadata is a release blocker because it will not be reliably applied by `MigrateAsync()`.
5. **For schema-startup bugs, prove the fix against clean PostgreSQL, not only InMemory tests.** Use Docker Compose with a fresh volume, check `__EFMigrationsHistory`, query the new columns/tables directly, and confirm `game1` starts and processes ticks.

## Shared-state GameState.CurrentTick corruption — always use isolated factories when mutating tick

Root-cause of a recurring CI failure pattern (April 2026, PR #360 dashboard/ledger caching):
- Several new `CompanyLedger_*` tests modified the shared `GameState.CurrentTick` via `db.GameStates.FindAsync(1)` using the shared `_factory`.
- `BuildingRecentActivity_AfterTicks_ReturnsPurchasedEvents` queries a time window `windowStart = currentTick - (limit - 1)`. When the tick was advanced to 9000–10000, entries seeded at tick 1 and 2 fell outside the window, causing a spurious assertion failure.
- The test passed in isolation but failed when run after the tick-mutating tests in the full suite.

**Rules to prevent recurrence:**
1. **Never modify `GameState.CurrentTick` (or any singleton game-state row) via the shared `IClassFixture`-backed `_factory`.** Any test that advances the game tick must use `await using var isolatedFactory = new ApiWebApplicationFactory()` so the mutation is scoped to a fresh, isolated database.
2. **The same rule applies to any singleton entity:** `GameState`, global config, or shared seeded data whose state is read by other tests in the suite.
3. **If a test passes in isolation but fails in the full suite, the root cause is almost always shared mutable state** — not test flakiness. Diagnose by checking which singleton was modified by a preceding test.
4. **Tests that need a specific tick value (e.g. year 2001 = tick ≥ 8760) must use an isolated factory,** seed their own game state, and run their assertions against the isolated HTTP client. Never rely on the shared factory's tick advancing to a convenient value.
5. **Existing tick-advancing tests that use the shared factory are pre-existing technical debt.** Do not add more; when fixing them is in scope, migrate them to isolated factories.

## `db.Cities.FirstAsync()` without OrderBy — always returns Delhi, not Bratislava

Root-cause of a pre-existing test failure (April 2026, PR #98 currency-aware pricing):
- `PlaceBuilding_MediaHouse_WithValidMediaType_SetsMediaType` used `db.Cities.FirstAsync()` expecting Bratislava (the affordable EUR starter city).
- In SQLite, TEXT primary keys are stored in a B-tree ordered by lexicographic UUID string value. The city whose UUID happens to sort first alphabetically is Delhi (INR), not Bratislava.
- Delhi lots are priced at ~14–18 M INR (FX rate ≈ 90.5). The default company starting funding-account balance in legacy tests is 1 000 000. `placeBuilding` failed with `INSUFFICIENT_FUNDS`, returning `data: null`.
- `WithValidMediaType` was the only test that actually reached lot lookup; all sibling MediaHouse tests check for early-validation errors (`INVALID_MEDIA_TYPE`) and return before any lot is queried, so they were unaffected.

**Rules to prevent recurrence:**
1. **Never use `db.Cities.FirstAsync()` without an explicit filter in tests.** Always use `db.Cities.FirstAsync(c => c.Name == "Bratislava")` when you want an affordable EUR-based starter city.
2. **When a test that uses `placeBuilding` fails with `INSUFFICIENT_FUNDS` or `data: null`, the first thing to check is which city is being used.** If the test obtained the city via unfiltered `FirstAsync()`, it is likely using Delhi (INR).
3. **`db.Cities.OrderBy(c => c.Population).FirstAsync()` also returns Bratislava** (smallest population = 475 000), which is a safe alternative ordering if city name must not be hardcoded.
4. **The `GetCities` GraphQL query orders by `Population ASC, Name ASC`**, so `cities[0]` from GraphQL is always Bratislava. For tests that need the city via GraphQL, use that query instead of direct EF access.

## Shared-factory Prague lot contamination — isolate tests that assert on ALL lots

Root-cause of a full-suite test failure (April 2026, PR #98 currency-aware pricing):
- `CityLots_PragueLots_HaveCzkScaledPrices` passed in isolation but failed in the full `GraphQlIntegrationTests` suite.
- Root cause: `CreateTestLotAsync(pragueId, "FACTORY,MINE", ..., price: 90_000m)` is called by several `FinishOnboarding_PragueCity_*` tests. These create EUR-priced test lots (90 000 EUR) in Prague and persist them in the shared factory database.
- When `CityLots_PragueLots_HaveCzkScaledPrices` ran, `cityLots(pragueId)` returned ALL Prague lots including these EUR-priced ones. The assertion `price > 1 000 000` then failed.
- Fix: use `await using var isolatedFactory = new ApiWebApplicationFactory()` so the test runs against a clean database with only properly CZK-scaled lots.

**Rules to prevent recurrence:**
1. **Any test that asserts on the FULL set of lots for a city (`cityLots(cityId)`) must use an isolated factory** if any other test in the shared factory class creates `BuildingLot` rows in that city via `CreateTestLotAsync`.
2. **`CreateTestLotAsync` always uses a fixed price (default 75 000, or a caller-supplied value) with `BasePrice = 0`.** This is intentionally EUR-level for affordability. When these lots exist in the shared factory DB for a non-EUR city, they will fail any assertion requiring local-currency prices (e.g., `> 1 000 000 CZK`).
3. **Tests that query aggregate data (all lots, all orders, all players) from the shared factory are inherently fragile** because other tests add rows. Use isolated factories for such assertions.

## Write-on-read bottleneck — read resolvers must never call SaveChangesAsync

Root-cause of a multi-second dashboard load regression (May 2026, PR #optimize-dashboard-performance):
- `GetMyCompanies`, `GetGameState`, and `GetCity` all called `BuildingConfigurationService.ApplyDuePlansAsync` + `db.SaveChangesAsync()` inside read-only GraphQL resolvers.
- With 50+ concurrent players, every `/dashboard` page load triggered a full-table write scan of `BuildingConfigurationPlans` across **all** players, not just the authenticated user.
- `GetGameState` and `GetCity` are public queries (no auth required), so anonymous visitors also triggered the write bottleneck.
- Fix: removed `ApplyDuePlansAsync` + `SaveChangesAsync` from all three resolvers. Plan application is now exclusively owned by `BuildingUpgradePhase` in the tick engine.
- Added `AsNoTracking()` to `GetGameState` and `GetCity` to prevent EF from pinning read-only entity graphs.
- Added per-user 5-second `IMemoryCache` to `GetMyCompanies` and 8-second cache to `GetGameState` to throttle burst concurrent reads.

**Rules to prevent recurrence:**
1. **GraphQL query resolvers (any method on the `Query` type) must never call `db.SaveChangesAsync()` or any method that writes to the database.** Writes in read paths block the entire table for the duration, causing multi-second latency for all concurrent users.
2. **`BuildingConfigurationService.ApplyDuePlansAsync` is owned exclusively by `BuildingUpgradePhase` in the tick engine.** No other call site is permitted. If you find a new call site, it must be removed immediately.
3. **Always add `AsNoTracking()` to EF Core queries in read resolvers.** Without it, EF pins loaded entities in the change tracker for the lifetime of the DbContext scope, increasing memory pressure and risking accidental writes from other code paths sharing the same scope.
4. **When adding a new GraphQL query resolver, verify it contains no writes** by grepping for `SaveChangesAsync`, `Add(`, `Remove(`, `Update(` and `ApplyDuePlansAsync` in the resolver method body. The read resolver must contain only `await db.Entity.AsNoTracking().Where(...).ToListAsync()` patterns.
5. **Test the invariant with a dedicated regression test**: seed a due plan, fire the read query via HTTP, then assert the plan still exists in the DB afterward. This test catches any future regression where a write sneaks back into the read path.
6. **For `Assert.True(currentTick >= 0)` in tests**: the game state is initialized with `CurrentTick = 0` in fresh InMemory databases. Any test asserting `currentTick > 0` (strictly positive) will fail because the initial tick is zero. Use `>= 0` for generic tick sanity checks.
7. **For test helpers generating account numbers with `DateTime.UtcNow.Ticks % N`**: use `N = 1_000_000_000_000_000L` (10^15) so the result is ≤ 15 digits, then `.ToString("D16")` pads to exactly 16 characters without risk of overflow. Extract into a `GenerateTestAccountNumber()` helper to avoid duplication.
8. **Minimum test coverage for any read-resolver optimization PR**: (1) unauthenticated access returns auth error; (2) multiple entities for the same user are all returned; (3) one player's query does NOT affect another player's data; (4) multiple due plans in the same entity are ALL preserved; (5) resolver returns correct data fields; (6) non-existent ID returns null; (7) IMemoryCache is populated after the first call; (8) second call returns cached value; (9) per-user cache is populated; (10) list query caches after first call; (11) all three seeded cities are returned by list query; (12) alphabetical ordering is preserved; (13) combined unauthenticated query is rejected. `DashboardPerformanceTests.cs` now has 22 tests covering all these cases.
9. **For combined GraphQL queries that mix `[Authorize]` and public fields:** HotChocolate may set `data: null` for the entire document when a non-nullable authorized field fails. Never call `.GetProperty(...)` on `data` without first checking `data.ValueKind == JsonValueKind.Object`. Always guard unauthenticated combined-query tests with `if (dataEl.ValueKind == JsonValueKind.Object)` before accessing nested properties.

## Building-offer concurrency tests — assert persisted invariants, not only response shape

Root-cause of recurring CI failure (May 2026, PR #379 follow-up):
- `AcceptBuildingOffer_ConcurrentRequests_OneSucceedsAndOneConflicts` assumed exactly one GraphQL success payload and one specific loser code.
- Under commit-time concurrency, the persisted state still settles correctly (single accepted transfer), but response payloads can vary (`OFFER_VERSION_CONFLICT`, `BUILDING_NOT_FOR_SALE`, `OFFER_NOT_FOUND`, `BUILDING_NOT_FOUND`) depending on timing.
- This made the test flaky in CI even when the core invariant (single transfer, accepted offer, no double-spend) held.

**Rules to prevent recurrence:**
1. **For concurrent mutation tests, primary assertions must target persisted invariants** (final owner, sale flag, accepted offer status, audit log), not a single response-code pair.
2. **Treat loser responses as an allowed set of conflict-like errors when multiple commit-time guards can race.** Do not overfit to one error code.
3. **If response-level success count is timing-sensitive, add a deterministic follow-up accept attempt (with latest `offerVersion`) when the first concurrent pair returns no success payload, then enforce exactly one success and exactly one committed transfer in persisted state.**
4. **Always include `BUILDING_NOT_FOUND` in conflict-like loser code sets for post-transfer ownership revalidation paths.**

- Read-time self-healing is not allowed: put a repair in `AppDbInitializer` or a tick phase. State a query must hand out for a later mutation (forex quotes, `FxQuoteStore`) stays in memory until the mutation records it (#812).
