# Infrastructure, auth and administration

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/infrastructure.md`) and read only the sections you need.

## Multiple game servers infrastructure
- The master website is the discovery and product-pitch surface. It lists active game servers and links players to the correct game frontend.
- The master registry lives in `projects/MasterApi`. Core files are `Program.cs`, `Data/MasterDbContext.cs`, `Types/Query.cs`, and `Types/Mutation.cs`.
- The master frontend landing page lives in `projects/master-frontend/src/views/HomeView.vue` and lists the `gameServers` query result from `MasterApi`.
- Game servers register themselves to `MasterApi` through the `registerGameServer` GraphQL mutation.
- Game-server registration is implemented in `projects/Api/Utilities/MasterServerRegistrationHostedService.cs` and configured through the `MasterServer` section in `projects/Api/appsettings*.json`.
- The registration contract uses `projects/MasterApi/Types/RegisterGameServerInput` fields: `registrationKey`, `serverKey`, `displayName`, `description`, `region`, `environment`, `backendUrl`, `graphqlUrl`, `frontendUrl`, `version`, `playerCount`, `companyCount`, and `currentTick`.
- The registration key in `projects/Api/appsettings*.json` must match `projects/MasterApi/appsettings*.json` for the game server to appear in the master frontend.
- Treat `frontendUrl`, `backendUrl`, and `graphqlUrl` as server-owned infrastructure metadata. Do not let the master frontend invent or mutate them client-side.

## Discord bot
- The master-server Discord bot lives in `projects/MasterApi/Utilities/Discord/` and is configured through the `DiscordBot` section of `projects/MasterApi/appsettings*.json` (`DiscordBotOptions`). It only starts when `Enabled` is true and `BotToken` is set.
- A single Discord server hosts both environments: every slash command is prefixed by `CommandPrefix` (`cap5` for production, `cap5stage` for staging), and staging/production run as separate Discord applications with their own bot tokens.
- Keep bot command logic in the testable `DiscordCommandService` (verify/deposit/withdraw/help); `DiscordBotHostedService` only does Discord.Net wiring and is not unit-tested. Verify awards the `MasterRankingBountyCodes.DiscordPlayer` bounty via `MasterRankingService`.
- Deposit/withdrawal command logic must reuse the shared `projects/MasterApi/Utilities/GoldTokenRequests.cs` helper so the bot and the GraphQL `Mutation.GoldTransfers.cs` stay in sync (note format `CAP-{id}`).
- The two-way chat bridge mirrors `DiscordBot:ChatChannelId` with in-game chat. Discord→game uses `postBridgedChatMessage` on each active game server (system-auth, same trust boundary as `purgePlayerAccountFromMaster`); game→Discord uses `forwardInGameChatToDiscord` on the master, driven by `projects/Api/Utilities/IngameChatToDiscordForwarderHostedService.cs` (gated by `MasterServer:ChatBridgeEnabled`). `BridgedChatMessageTracker` is the loop guard on both sides.
- Setup is documented in `docs/discord-bot-setup.md`.

## Game administration and news feed
- MasterApi is the source of truth for shared game administration metadata and the cross-server news feed. The core persistence types are `GlobalGameAdminGrant`, `GameNewsEntry`, `GameNewsEntryLocalization`, and `GameNewsReadReceipt` in `projects/MasterApi/Data/Entities/`.
- The game frontend must continue to use the local game API as its only GraphQL endpoint. Game-admin and news data are proxied through the game API via `projects/Api/Utilities/MasterGameAdministrationService.cs` and exposed to the frontend through `gameAdminSession`, `gameAdminDashboard`, `gameNewsFeed`, and the related mutations.
- Local game administrators are controlled by the game-server `Player.Role == ADMIN`. Root administrators and global game administrators are controlled by MasterApi (`GameAdministration.RootAdministratorEmails` config plus `GlobalGameAdminGrant` rows keyed by email).
- `GameNewsEntry.targetServerKey == null` means a global feed item visible across all games. A non-null `targetServerKey` means the item is local to one game server.
- `CHANGELOG` entries are the canonical place to communicate notable shipped changes. `NEWS` entries are for live-ops announcements, incidents, and server-specific messaging.
- Whenever you ship an interesting player-visible feature, economy/balance change, admin/security change, or live-ops improvement, also add or update a published changelog/news entry in the MasterApi-backed feed data so players can discover it in-game. Do not leave the feed stale after meaningful changes.
- Every published news/changelog entry must include `en`, `sk`, and `de` localizations. Use safe rich HTML suitable for DOM sanitization in the game frontend.
- If a change should be visible across all game servers, publish it as a global `CHANGELOG` entry. If it only affects one game shard or one local incident, publish it as a server-scoped `NEWS` entry.

## Authentication
- JWT tokens are obtained either via `register`/`login` GraphQL mutations or via Biatec OIDC `/authorize` redirect flow that returns a JWT to `/auth/callback`.
- Tokens are stored in `localStorage` under `auth_token` and `auth_expires` keys.
- The GraphQL client automatically attaches the JWT token as a Bearer token in the `Authorization` header.
- The auth store (`src/stores/auth.ts`) provides `initFromStorage()`, `register()`, `login()`, `startBiatecOidcSignIn()`, `completeBiatecOidcSignIn()`, `fetchMe()`, and `logout()`.
- The master portal auth store (`projects/master-frontend/src/stores/auth.ts`) must support the same dual mode (`register/login` + Biatec OIDC callback at `/auth/callback`) and schedule proactive renewal before OIDC token expiry.
- `initFromStorage()` is called in `App.vue`'s `<script setup>` so the token is available to all views.
- Token expiry: 120 minutes for native tokens (HS256). Biatec OIDC tokens are issuer-managed and must be validated by issuer, audience, lifetime, and signature.
- Security requirements for OIDC: always validate callback `state`/`nonce`, never trust unvalidated callback tokens for privileged decisions, and keep `iss`/`aud`/signature validation enforced server-side.

## Docker Compose startup debugging (clean PostgreSQL)
- Do not use or recreate the legacy manual migration scripts (`Manage-ApiMigrations.ps1`, `Manage-MasterMigrations.ps1`). Use `projects/Api/scripts/New-AppMigration.ps1` to scaffold new code-first PostgreSQL migrations and `projects/Api/scripts/Remove-AppMigration.ps1` only to undo the last un-applied scaffold. Startup migrations must still run from application boot (`MigrateAsync()` in initializers) against PostgreSQL.
- The canonical clean-start command sequence is:
```bash
cd projects
docker-compose down -v --remove-orphans
docker-compose up --build -d
docker-compose ps
docker-compose logs --no-color --tail=200 postgresmaster masterapi game1
```
- `postgresmaster` must be `healthy` before APIs start. Compose health checks are required so APIs do not crash on first boot while PostgreSQL is still initializing.
- Keep PostgreSQL data mounted at `/var/lib/postgresql/data4` and bootstrap all required databases (`gamemaster`, `game1`) using `docker/postgres-init/01-create-game-databases.sql` for clean-volume startup.
- For local container-to-container PostgreSQL connections, include `SSL Mode=Disable` in connection strings so containers do not require local TLS certificates.
- Local compose APIs run HTTP inside the containers (`ASPNETCORE_URLS=http://+:44364` and `http://+:44356`). Do not switch compose back to HTTPS unless a server certificate is mounted and configured; container-to-container URLs such as `MasterServer__ApiUrl` must also use `http://masterapi:44364/graphql`.
- If startup fails, triage in this order: (1) `docker-compose ps -a` container status, (2) PostgreSQL health/log readiness, (3) existence of `gamemaster` and `game1` databases, (4) API migration logs, (5) GraphQL health checks (`http://localhost:44364/graphql`, `http://localhost:44356/healthz`).

## Admin feature routing — End Shard in orphaned component

Root-cause of a quality failure (May 2026, PR #405 / Endgame Win Condition):
- The "End Shard" admin section was added to `AdminDashboardContent.vue` — but the `/admin` route had been migrated to redirect to `OperationsOverviewView.vue`.
- `AdminDashboardContent.vue` was never rendered by any active route, so the feature was completely inaccessible at runtime.
- The E2E test for the End Shard button correctly failed in the previous session, exposing the routing mismatch.
- Additionally, the full End Shard flow (enter reason → click confirm → see success) was only covered by a button-visibility assertion, not by a full interaction test. Confirmation dialog, cancel, and non-admin access denial tests were all missing.

**Rules to prevent recurrence:**
1. **Before adding an admin feature to a component, verify which Vue component is actually served at the target route.** Check `src/router/index.ts` for the exact component mount, not just the directory for admin-related files.
2. **For any admin section with a destructive action (End Shard, Reset Player, Purge Data), add E2E coverage for the full lifecycle:** (a) button visible for admin; (b) confirmation dialog appears; (c) cancel dismisses dialog without action; (d) confirm triggers success; (e) non-admin user cannot see the button.
3. **When an admin component gets orphaned by router changes, audit it for features** (grep for router.ts references to that component) and either delete the orphan or move its features to the active component before committing.
4. **The minimum E2E test surface for an admin destructive mutation is 4 tests:** admin visibility, confirmation flow (full success), cancel flow, and non-admin access denial. A single button-visibility test is insufficient.

## Master portal mock-api — gameServers query contains "me" as substring

Root-cause of a quality failure (April 2026, PR #180 master portal):
- The master-frontend E2E mock-api helper intercepted `me` queries by checking `query.includes('me')`.
- The GraphQL query for game servers is named `gameServers` — which contains "me" as a substring (ga**me**Servers).
- This caused the `me` handler to fire instead of the `gameServers` handler, returning an auth error and showing `"Not authenticated."` as the server list error.
- This is the same root-cause pattern documented in the game-frontend memory about `isStandaloneMeQuery`, but in the master-frontend mock it wasn't guarded.
- All 11 server-list E2E tests failed silently until the debug approach of printing `state-message` content revealed the error.

**Rules to prevent recurrence:**
1. **In any `me` query handler in a mock-api helper, ALWAYS exclude other query names that contain "me" as a substring.** The guard must be:
   ```ts
   if (query.includes('me') && !query.includes('gameServers') && !query.includes('mySubscription') && !query.includes('prolongSubscription'))
   ```
2. **After writing a new mock-api helper, verify it with a debug test that prints the `.state-message` content** to confirm the correct handler is firing, not a false-positive substring match.
3. **GraphQL field/query names containing "me" as a substring** (e.g., `gameServers`, `mySubscription`, `performance`, `schema`, `comment`, `rename`) must be explicitly excluded from the `me` query handler.
4. **Apply the same pattern as the game-frontend `isStandaloneMeQuery()` helper** to master-frontend and any future portal mock-api helpers.

## Shared-auth regression prevention — impersonation claims and public service queries

Root-cause of a quality failure (April 2026, PR #313 shared auth):
- The shared-auth sync service added `capitalism/effective-player-id` to **every** authenticated game session, not just impersonated sessions or master-issued tokens that needed local-player mapping.
- `ClaimsPrincipalExtensions.IsImpersonating()` only checked for the presence of that claim, so every normal authenticated session was treated as impersonation. `AdminAuditLoggingMiddleware` then ran on normal mutations and called `SaveChangesAsync()` after failed requests, which persisted stale tracked entities and broke onboarding conflict-retry tests.
- On the master side, `gameNewsFeed` was accidentally left behind a GraphQL `[Authorize]` gate even though the service/public news-feed contract is intentionally queryable without a bearer token when the request uses the server/service input contract.

**Rules to prevent recurrence:**
1. **Never use the mere presence of `effective-*` claims as the impersonation check.** `IsImpersonating()` must compare the authenticated actor ID and the effective player ID; equal IDs mean a normal session, different IDs mean impersonation.
2. **When a post-request middleware writes to EF Core after `await next(context)`, clear stale tracked state first or use a fresh context.** Otherwise a failed mutation can leave tracked entities behind and the middleware's later `SaveChangesAsync()` can accidentally persist or re-save them.
3. **After changing token-validation or claim-sync code, rerun the full backend suites, not just auth-focused tests.** At minimum this means the full `Api.Tests` Release suite and the full `MasterApi.Tests` suite, because regressions can surface in unrelated flows like onboarding conflict recovery and news read-receipts.
4. **MasterApi news-feed service endpoints are intentionally public/service callable unless the ROADMAP says otherwise.** Do not add `[Authorize]` to `gameNewsFeed`; draft visibility is controlled by `requesterEmail` + admin checks, not by bearer auth alone.

## Ranking telemetry duplicate-signature reservation — never rely on check-then-save

Root-cause of a production failure (May 2026, `IX_RankingTelemetryEventSignatures_SignatureHash`):
- `RankingTelemetryValidator.ValidateAndTrackAsync` used `AnyAsync(signatureHash)` and only queued the `RankingTelemetryEventSignature` insert for a later shared `SaveChangesAsync()` in `MasterRankingService.IngestEventAsync`.
- Two concurrent identical telemetry ingests could both pass the read check before either wrote the reservation row.
- PostgreSQL correctly rejected the loser on the unique index with `23505 duplicate key value violates unique constraint "IX_RankingTelemetryEventSignatures_SignatureHash"`, surfacing as a raw `DbUpdateException` from the later event save.

**Rules to prevent recurrence:**
1. **For ranking telemetry replay protection, reserve the `RankingTelemetryEventSignatures` row immediately, not at the tail end of a later shared save.** `AnyAsync(...)` is only a fast-path rejection; the unique index is the real guard.
2. **Wrap `Mutation.IngestRankingEvent` in a relational transaction whenever telemetry validation writes a signature reservation and a later ranking-event save must succeed or fail atomically.** If the later event insert fails (for example duplicate proof reference), roll back the signature reservation too.
3. **Translate `IX_RankingTelemetryEventSignatures_SignatureHash` unique violations into the domain error `DUPLICATE_EVENT_SIGNATURE` instead of leaking a raw `DbUpdateException`.** Persist the duplicate-audit row only after rolling back the failed ingest transaction.
4. **Keep MasterApi telemetry schema changes code-first.** If this flow ever needs a new column, index, or table, update the C# entity and `MasterDbContext` first, scaffold the PostgreSQL EF migration from `projects/MasterApi`, and let startup apply it automatically. Never hot-fix the PostgreSQL schema first or hand-author migration metadata.

## API key requests

- `ApiKeyScopeMiddleware` refuses any API-key request it cannot read in full (JSON body with a `query`; no multipart).
- Decide by field name only through `GraphQlRootFields.Of`, which expands fragments.
- A company-bound key passes every mutation argument as a variable with the argument's name (`updateCompanySettings(input: $input)`), supplied in `variables`.
