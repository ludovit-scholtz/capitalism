# Architecture and conventions

Detailed rules and lessons learned. `AGENTS.md` holds the short version and wins if the two disagree.
Search the headings (`rg "^## " docs/agents/architecture.md`) and read only the sections you need.

## Repository structure
- Root repository contains both frontend and backend.
- Game backend API lives at `projects/Api` (ASP.NET Core).
- Master backend API lives at `projects/MasterApi` (ASP.NET Core).
- Shared backend declarations/calculations live at `projects/Shared` (class library referenced by both APIs).
- Backend tests live at `projects/Api.Tests`.
- Game frontend Vue app lives at `projects/frontend`.
- Master frontend Vue app lives at `projects/master-frontend`.
- Flutter mobile app lives at `projects/flutter_app` (mirrors `projects/frontend`'s screens against the same game GraphQL API; see `docs/agents/flutter.md`).
- The deployed backend is available at `https://capitalism.de-4.biatec.io/graphql`.
- Main game frontend source files are in `projects/frontend/src`.
- Main master frontend source files are in `projects/master-frontend/src`.
- Views (page-level components) are in `src/views/`.
- Reusable components are in `src/components/`, organized by feature (e.g., `layout/`).
- TypeScript type definitions are in `src/types/`.
- Pinia stores are in `src/stores/`.
- Game frontend GraphQL client helper is in `projects/frontend/src/lib/graphql.ts`.
- Master frontend GraphQL client helper is in `projects/master-frontend/src/lib/graphql.ts`.
- Global CSS styles and design tokens are in `src/assets/styles/main.css`.
- Game frontend router configuration is in `projects/frontend/src/router/index.ts`.
- Master frontend router configuration is in `projects/master-frontend/src/router/index.ts`.

## Technology and conventions
- Frontends use Vue 3 + TypeScript + Vite.
- Game backend uses ASP.NET Core 10, Hot Chocolate GraphQL, Entity Framework Core (PostgreSQL in runtime), and JWT bearer authentication.
- Master backend uses ASP.NET Core 10, Hot Chocolate GraphQL, and Entity Framework Core to store the live game-server registry.
- `projects/Api` runs on PostgreSQL in normal runtime. Design-time EF migrations for the game API must be scaffolded against PostgreSQL via `projects/Api/Data/AppDbContextFactory.cs` and the `GameCatalog` connection string.
- **Code-first is the required backend workflow.** Define schema changes in the C# entity/model/DbContext configuration first, then scaffold the PostgreSQL migration from that model. Do not treat PostgreSQL as the source of truth.
- **Put cross-API backend constants and pure calculation helpers into `projects/Shared`** so `Api`, `MasterApi`, and their tests consume one source of truth (for example `MasterRankingBountyCodes`).
- **Use the repository migration scripts for game API model changes.** From `projects/Api`, create a migration with `pwsh ./scripts/New-AppMigration.ps1 -Name <MigrationName>` and remove the last un-applied scaffold with `pwsh ./scripts/Remove-AppMigration.ps1`.
- **Never create EF migration `.cs` files by hand.** If a migration needs custom SQL, scaffold it first so EF generates the `.Designer.cs`, `[Migration]`, `[DbContext]`, and snapshot metadata, then edit the generated `Up()`/`Down()` methods.
- **Never hand-edit migration snapshots as a substitute for model changes.** `Data/Migrations/AppDbContextModelSnapshot.cs` must stay generated output from the C# model.
- **SQLite is forbidden in this repository.** Do not add `UseSqlite`, `Microsoft.Data.Sqlite`, or SQLite-specific schema/query logic.
- **All automated tests must use EF Core InMemory provider** (unique database name per test scope/factory) instead of SQLite files or `:memory:` connections.
- **SQL commands are allowed only inside EF migration files.** In runtime services/initializers/tests, use LINQ and EF APIs only.
- **Do not use `FromSqlInterpolated`, `FromSqlRaw`, or `ExecuteSql*` in runtime services/initializers/tests.** Use LINQ and EF APIs only; if legacy schema drift requires compatibility filtering, materialize with LINQ and perform safe in-memory matching rather than raw SQL.
- When a backend model changes, always add the corresponding EF migration via `projects/Api/scripts/New-AppMigration.ps1` and make the startup upgrade path safe for a server restart onto the new build.
- Never swallow `MigrateAsync()` failures for the game API. If schema upgrade fails, startup must fail so the server does not continue running with runtime `column does not exist` errors.
- For every API model/migration change, add or update regression tests using EF InMemory to verify initialization and runtime behavior (idempotent startup, seeded data, and updated domain flow).
- Frontends communicate with their backend exclusively via GraphQL using lightweight fetch-based clients.
- The game frontend GraphQL endpoint URL is configured via `VITE_GRAPHQL_URL` environment variable (defaults to `https://capitalism.de-4.biatec.io/graphql`).
- The master frontend GraphQL endpoint URL is configured via `VITE_MASTER_GRAPHQL_URL` environment variable (defaults to `https://localhost:44364/graphql`).
- State management uses Pinia with the Composition API (`defineStore` with `setup` function syntax).
- Routing uses Vue Router 5 with lazy-loaded route components (except the home page).
- Follow existing formatting conventions from `projects/frontend/.prettierrc.json`:
  - `semi: false`
  - `singleQuote: true`
  - `printWidth: 100`
- Follow the same formatting conventions for `projects/master-frontend/.prettierrc.json`.
- Keep changes minimal and scoped to the issue being solved.
- Frontend Font Awesome icons are centrally registered through `projects/frontend/src/lib/fontAwesomeIcons.ts`; whenever a Vue file adds or changes a `['fas', '...']` icon (including dynamic ternaries such as chevron up/down), update that shared registry in the same change and keep `src/lib/__tests__/fontAwesomeIcons.test.ts` green so runtime does not fail with `Could not find one or more icon(s)`.
- For raw multiline frontend GraphQL query strings in stores/composables, add or update a focused unit test that exercises the exact query string and catches brace/field drift before runtime. A malformed inbox query can silently leave count-only UI paths working while the main panel stays empty.
- For any UI change or new UI behavior, add or update Playwright end-to-end tests that cover the user-visible flow.
- Use `<script setup lang="ts">` in all Vue single-file components.
- Use scoped styles (`<style scoped>`) in Vue components.
- Keep each Vue component in a single `.vue` file. Do not split Vue `template`, `script`, or `style` blocks into separate sidecar files (for example external `.css` via `<style scoped src=...>`).
- Use CSS custom properties (variables) defined in `main.css` for theming/colors.
- Prefer semantic HTML elements and accessibility attributes.
- Use `@/` path alias for imports from the `src` directory.
- Default local development ports are: game frontend `5173`, master frontend `5174`, game API `5095`, master API `44364`.

## File size and architecture guidelines
- **No source file should exceed 500 lines.** When a file approaches or exceeds this limit, split it proactively.
- **Backend C# classes**: use `partial class` to split large GraphQL Query/Mutation types by domain (e.g., `Query.Building.cs`, `Mutation.Lending.cs`). Each partial file should group related methods under a single domain.
- **Frontend Vue components**: extract reusable logic into composables (`src/composables/`) and break large templates into child components (`src/components/<feature>/`). Keep view files focused on layout and composition, not business logic.
- **Frontend Vue SFC format**: keep component `template`, `script`, and `style` together inside the same `.vue` file. Componentization into child `.vue` files is allowed, but sidecar template/script/style files are not.
- **Frontend types**: split `src/types/index.ts` into domain-specific files (e.g., `types/building.ts`, `types/market.ts`) with a barrel re-export from `index.ts`.
- **E2E mock helpers**: split large mock-api files by domain (e.g., `mock-api-building.ts`, `mock-api-exchange.ts`).
- **CSS/styles**: keep component-scoped styles inside the owning `.vue` file (`<style scoped>`). Prefer Tailwind utilities for spacing and colors; keep scoped CSS for component-specific or complex visual rules.
- When creating new features, plan the file structure upfront so files stay under the 500-line limit from the start.
