# AGENTS.md

Self-hosted gym and nutrition tracker ("Plate", the same Latin name in Bulgarian) used by Antoan, his father and friends he invites. The full specification is in `SPEC.md`; read the sections that touch your change. Every build phase in it is done; a new piece of work that needs one goes after the last numbered phase, above "Later".

## Stack
.NET 10, ASP.NET Core MVC + Razor + htmx 2.0.x, EF Core + PostgreSQL 18 (Npgsql), ASP.NET Core Identity, OpenRouter API, USDA FoodData Central subset, Open Food Facts API v3, xUnit + FluentAssertions + Testcontainers, Playwright for browser tests, docker-compose. Deployed on the home server "wizard" at `~/docker/plate`, public at `https://plate.peychev.uk` through its Cloudflare Tunnel.

Projects: `src/Plate.Core` (domain and pure calculations), `src/Plate.Web` (MVC app, EF, CLI commands), `tests/Plate.Core.Tests`, `tests/Plate.Web.Tests` (integration, real Postgres), `tests/Plate.E2E.Tests` (Playwright, Chromium and WebKit), `tests/js` (Node tests for client scripts, service worker, scanner, deploy and translation tooling, and seed data).

## Commands
- All checks, as CI and `tools/deploy.sh` run them: `bash tools/check.sh` (JS tests, restore, Release build with `-warnaserror`, every .NET test). CI's run of it on the pull request is the authority for "done"; a plain `dotnet build` doesn't enforce warnings as errors.
- Tests: run `dotnet test` per project, one at a time (`tests/Plate.Core.Tests`, `tests/Plate.Web.Tests`, `tests/Plate.E2E.Tests`), or use `bash tools/check.sh`. A solution-wide `dotnet test` runs Web and E2E concurrently, each class with its own Postgres, and can fill Docker Desktop's disk. One class: `dotnet test tests/Plate.Web.Tests --filter "FullyQualifiedName~FeedbackTests"`
- On wizard, start every build and test run through `tools/one-at-a-time.sh`, as in `tools/one-at-a-time.sh dotnet test tests/Plate.Web.Tests --filter "..."`. It waits until no other one is running there, in any worktree; `tools/check.sh` does so by itself. Two at once take about twice as long each and push the live containers into swap. The wait can be longer than a command's time limit, so run it in the background.
- JS tests: `node --test tests/js/*.test.cjs` (Node 24 or newer)
- Tools: `dotnet tool restore` (dotnet-ef is a local tool)
- Add migration: `dotnet ef migrations add <Name> --project src/Plate.Web --output-dir Data/Migrations`
- Run locally: `docker compose -f docker/docker-compose.dev.yml up -d db`, then `dotnet run --project src/Plate.Web`
- Full stack (on wizard): `docker compose -f docker/docker-compose.yml up -d` runs `ghcr.io/antoanbg3/plate:main` (pulled when missing; the CI deploy tags the image it deployed as `:main`, so a rollback leaves the older one there). To build from source instead, from a checkout of the commit you want: `APP_VERSION=<sha> docker compose -f docker/docker-compose.yml -f docker/docker-compose.build.yml up -d --build`
- Deploy: pushing `main` runs CI (`.github/workflows/ci.yml`), which publishes the image to GHCR and deploys it to wizard automatically (pull, dump, health check on the new version, rollback on failure); never run `tools/deploy.sh` after a normal merge. A manual workflow run without `image_tag` only publishes and deploys from `main`. `tools/deploy.sh` is the manual fallback for when GitHub Actions or GHCR is down: from a clean `main` it runs the local checks, dumps the database, copies the checkout and builds on wizard with the build overlay, then waits for the new version. It refuses a commit whose GitHub CI run failed and waits for one still running. `tools/deploy.sh --dry-run` shows what would change; `--skip-ci` skips the GitHub check.
- Feedback from the app (reports, parse ratings, errors): `ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback digest`; `docs/feedback-triage.md` has the commands and the triage workflow. It has skill frontmatter: an agent that loads skills from a folder gets it as a `feedback-triage` skill through an untracked symlink, `<skills folder>/feedback-triage/SKILL.md` → `docs/feedback-triage.md`.
- Admin over SSH (SPEC section 12), as `dotnet Plate.Web.dll` commands: `create-user`, `reset-password`, `delete-user`, `invite create|list|revoke`, `role grant|revoke|list` (the only role is `dev`), `ai show|set-model|set-effort|set-key|clear-key|test`, `admin audit`. SPEC sections 9, 11 and 12 and `feedback --help` have the full list, including `admin refresh-barcode`, `admin fill-categories`, `admin warm-names`, `ai test label` and the other `feedback` subcommands. The web admin area at `/admin` is for Antoan's phone; agents use the CLI.

Test environment:
- Docker Desktop must be running. Web and E2E tests start their own `postgres:18` through Testcontainers; without Docker every one fails in about 1 ms, which is an environment problem, not a code one. `tools/check.sh` stops early with a message.
- If pulls fail with "authentication required", run `docker pull testcontainers/ryuk:0.14.0` once.
- Each Web and E2E test class gets its own database copied from a template, and classes run in parallel. New classes use `IClassFixture<PostgresFixture>` (Web) or `IClassFixture<E2EFixture>` (E2E), not a shared collection.
- Cadence: per change, run the affected Web and E2E test classes, all Core tests and, for a script, the JS tests. Leave the full Web and E2E suites to the pull request's CI, which runs them in about two minutes on GitHub's machines; on wizard they take about ten, on the four cores that also serve the live apps. Run `bash tools/check.sh` locally only when GitHub Actions is down, or when a change to the test fixtures or `check.sh` itself needs looking into. Never run a full suite locally while CI runs the same commit.
- A test script must exit non-zero on failure. Don't pipe test output through `grep` in a way that hides the exit code.
- A Web test class takes `AppFixture` instead of `PostgresFixture` when its tests use the app over HTTP, each signs in an account of its own, and none needs settings or stubs of its own or depends on rate limits, the memory cache or singletons such as the daily totals: one app then serves the whole class. An `AppFactory` in a field starts one app per test; in the classes that changed, `AppFixture` saved over a third of the processor time and half the memory.

## Rules
- `Plate.Core` has no references to EF Core, ASP.NET Core, or HttpClient. All calculations live there as pure functions.
- Every calculation in SPEC section 5 gets unit tests covering the listed edge cases before it is wired into the UI.
- Every user-owned query is scoped to the current user. Never trust IDs from the client without an ownership check. New user-owned tables get a query filter on `UserId`, a cascade from `AspNetUsers`, an entry in `DataExport`, and a line in the account-deletion test.
- No business logic in controllers or views.
- No secrets in the repository. Configuration comes from environment variables; keep `docker/.env.example` up to date. Never print the Telegram or OpenRouter credentials found on wizard.
- Weights in kg, energy in kcal. "Day" values are `DateOnly` in the user's time zone, never UTC dates.
- Use async EF calls with `CancellationToken` throughout.
- Do not add NuGet packages or front-end libraries beyond those in SPEC.md without a clear reason stated in the commit message.
- Mobile-first: test layouts at 390 px width. Touch targets at least 44 px.
- No CDNs. Front-end libraries are pinned copies in `wwwroot/lib`, precached by the service worker. A new script in `_Layout.cshtml` also goes in `sw.js`'s `PRECACHE`, with the cache name bumped. Changing anything under `wwwroot/lib` also bumps `LIB` in `sw.js` (then `UPDATE_SW_LIB=1 node --test tests/js/sw-lib.test.cjs`).
- Persistent production data uses bind mounts under the stack folder, never Docker named volumes. `docker/docker-compose.dev.yml` uses a throwaway named volume for local development only.
- Anything on wizard that needs sudo (the backup script, system config) is written up as an exact command for Antoan to run.

## Text and translations
- Every user-facing string goes through the localizer (`L["..."]` in views and code, `t("...")` in scripts, listed in `Features/Localization/ScriptText.cs`). After adding or removing strings, regenerate the catalogue with `GYM_WRITE_KEYS=1 dotnet test tests/Plate.Web.Tests --filter CatalogueTests`. Then add the Bulgarian to `Resources/strings.bg.json`; `BulgarianCatalogueTests` fails on a missing or orphaned translation. `GYM_WRITE_KEYS` and the `gym-*` / `gym.` names elsewhere are legacy from the app's earlier name and deliberate; don't rename them.
- Bulgarian uses the informal "ти" and the app's own screen and button names as they already appear in `strings.bg.json`. Edit that file in place: don't re-sort or reformat it, since a whole-file reorder buries the real change. `node tools/i18n/translate.mjs` drafts missing translations through OpenRouter (`--dry-run` to preview), keeping existing keys in place and appending new ones; review the drafted Bulgarian by hand.
- Text never assumes there are only two users. Shared things are saved "for everyone" or for "other users".
- Numbers are written with a dot in both languages.

## Interface
Each of these was missed once and came back as a complaint from a phone, with every test passing.
- **Look at it.** Before calling a visible change done, take screenshots at 390 px in dark and light, in Bulgarian, and look at them, including what is above, below and behind the new part. A new card was stuck to the one above it because no test measured the gap.
- **Use what the app has.** Find the closest existing screen first and copy its parts: `.fd-card` with a heading, `.textarea`, `.segmented`, `.switch`, the round checks, the sheets. No native checkbox, bare input or row of text links where the app has its own.
- **Explanations go behind a ?** (`.info-wrap`, `.info-btn`, `.info-popover`), not in fine print under a card.
- **What floats must stand out.** In dark mode `--material` is almost the colour of the Food cards, so a bar over them uses `--surface-2`, a border and `--shadow-float`.
- **Actions stay in reach.** On a page that scrolls, an action for the whole page goes in the top bar (the `TopbarTrailing` section) or a floating bar, not in a header that scrolls away.
- **One action, one way.** The same action from two places (a swipe, a selection, an entry's page) uses the same sheet, request, icon, colour and Undo. Extend the flow that exists instead of adding a second one.
- **Switches say what on means,** in the positive, and their default is true as it stands: "Count this day", on, not "Not everything is logged", off.
- **Nothing jumps.** A state such as Saved or a check takes a place already there instead of pushing the rest of the page.

## Changes that need extra care
These came up in reviews; check them before calling a change done.
- **Client storage keys.** Per-account keys are scoped by user. `wwwroot/js/queue.js` holds pending sets (`gym.pendingSets.v2.<user>`) and pending feedback (`gym.pendingFeedback.v2.<user>`) in `localStorage`; `session.js` holds the rest timer (`gym.restTimer.v2.<user>`) and set drafts (`gym.setDrafts.v2.<user>`) in `localStorage`; `site.js` holds food-review drafts (`plate.food-reviews.<userId>`) and the foods picked on the Search tab (`plate.food-picks.<userId>`) in `sessionStorage`; `push.js` keeps this browser's notification address (`plate.push.<userId>`) and the dismissal of its Today card (`plate.push.card.dismissed.<userId>`) in `localStorage` and whether the server was told this session (`plate.push.checked.<userId>`) in `sessionStorage`; `install.js` keeps the install-hint dismissal (`gym.installHint.dismissed.<user>`) in `localStorage`, `feedback.js` the last errors (`gym.recentErrors.v2.<user>`) in `sessionStorage`, and `motion.js`, `pages.js` and `progress.js` unscoped `gym.nav`, `gym.seen` and `gym.charts.seen` in `sessionStorage`. Renaming or versioning a key must migrate what is under the old key, or give the user a way to deal with it. Never leave pending work where nothing reads it. Write a `tests/js` test that starts with the old key populated. The `gym.` key prefixes and the `gym-static-vNN` and `gym-lib-v1` service worker cache names are historical; don't rename them casually.
- **Stored JSON.** A jsonb column or any persisted payload has fixed property names of its own, independent of the C# records it maps to, plus a test that pins a literal JSON sample (see `TargetDayValues` and `TargetDayValuesTests`). Otherwise a rename silently reads old rows back as zeros.
- **History.** Past days, charts and summaries must show the values in force then, not values recomputed from today's profile. When a change alters what existing rows display, compare the same past day before and after the change.
- **Corrections show at once.** When someone corrects what a stored or weekly result was worked out from, today's value follows straight away and past days stay. Test it as they would see it: change the day, then read today's target. Marking half-logged days once changed nothing for a week.
- **Dropped columns.** The deploy's automatic rollback brings back the old image, not the database. Before merging a migration that drops or renames something, run it on a throwaway copy of the live database on wizard, and say in the pull request how to go back.
- **GET requests.** Don't write on every page load. Read first and write only when something changed.
- **Migrations.** Look at the generated migration and the model snapshot; `TargetHistoryModelTests` asserts there are no pending model changes (`HasPendingModelChanges()` covers the whole model).
- **Regression tests.** A new test must fail without the fix. Check that once, by reverting the fix locally, before relying on the test.

## Workflow
- Work one phase at a time. Within a phase, finish and test one feature before starting the next.
- Work on a branch; `main` is what gets deployed.
- Work for Antoan's diploma exam goes on the long-lived `diploma` branch, never on `main`: read `diploma/README.md` there first. `main` is merged into it, never the other way round.
- No AI attribution anywhere in this public repository: no co-author or session trailers in commits or pull requests, and no mention of the AI coding tools used to write it in commits, code, docs or file names.
- Commit as you go: small, focused commits with descriptive messages (what changed and why, no filler), one concern per commit. Don't leave a branch's work uncommitted for review.
- Before saying a task is done, run the affected tests (Cadence, above), open the pull request and wait for its CI to pass: that is the full gate. Report the actual results of both. If tests could not run (no Docker, no network, no Actions), say so instead of reporting a pass.
- If the spec is ambiguous or seems wrong, stop and ask instead of guessing. When a change alters behaviour described in SPEC.md, update SPEC.md (and README.md where it explains the behaviour) in the same commit.
- Add a What's new entry only for a major new user-facing feature: something users can now do that they couldn't before, such as a new screen, flow or capability. Bug fixes, small UI tweaks, wording, performance, refactors, admin-only, CLI and log changes get no entry; say in the report that none was added. Once the deploy is verified: `ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback changelog add --en "..." --bg "..." --version <sha>`, one entry per feature. One or two plain sentences on what the user can now do and where to find it, no internal detail; Bulgarian uses the informal "ти" and the app's own screen and button names from `strings.bg.json`. Match the tone of `feedback changelog list`.
- If you can't reach wizard over SSH, write the exact commands for Antoan to run instead of skipping the step.

## Communication
Antoan prefers concise answers in plain prose: no emojis, few headers, no filler or praise, and not too many em dashes. Be direct about problems in his approach or in existing code. When unsure, say so and verify (read the code, run it) instead of guessing.
