# Development

[Plate](../README.md) · [Documentation](../README.md#documentation)

## Architecture and stack

| Layer | Technology |
|---|---|
| Runtime | .NET 10 (LTS), ASP.NET Core MVC + Razor views |
| Front end | Plain CSS (`tokens.css`, `app.css`), vanilla JS modules, htmx 2.0.x, Chart.js 4.5, `barcode-detector` (ZXing-C++ WASM), self-hosted Fira Sans font. No CDNs and no Node build pipeline. |
| Database | PostgreSQL 18 with `pg_trgm`, EF Core + Npgsql |
| Auth | ASP.NET Core Identity (passwords + WebAuthn passkeys), sliding 30-day `__Host-` cookie, lockout, IP and per-user rate limits |
| AI (optional) | OpenRouter API (typed `HttpClient`) for food parsing, matching, naming, estimation, setup chat, weekly summary, label reading, meal photos, and voice input; built-in fallback when no key is configured |
| Food data | Local USDA FoodData Central subset, Open Food Facts API v3, curated Bulgarian items, optional local dishes CSV |
| Tests | xUnit + FluentAssertions, Testcontainers (`postgres:18`), Playwright (Chromium and WebKit), Node.js test runner |

### Repository layout

```text
Plate.slnx
src/
  Plate.Core/            Domain entities, enums, and pure calculation services (no EF, HTTP, or ASP.NET references)
  Plate.Web/             MVC controllers, Razor views, feature services, EF migrations, seeds, CLI commands, static assets, PWA
tests/
  Plate.Core.Tests/      Unit tests for all domain math and rules
  Plate.Web.Tests/       PostgreSQL integration tests via Testcontainers, including user isolation and translation checks
  Plate.E2E.Tests/       Playwright browser tests (Chromium and WebKit at 390 px and 320 px)
  js/                    Node.js tests for client scripts, service worker, scanner, deploy and translation tooling, and seed data
docker/                  Dockerfile, production compose, build override, dev Postgres compose, local override, and .env.example
tools/                   Checks, deployment, image smoke test, restore drill, dump pruning, food data pipeline, benchmarks, perf probes
docs/                    User, hosting, administration and development guides, screenshots and project notes
design-samples/          Scripts that drive the running app for screenshots, motion and timing (dev only, excluded from Docker image)
```

---

## Local development

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned in [global.json](../global.json))
- Node.js 24 or newer (for JavaScript tests and food/i18n helper scripts)
- Docker Desktop (for local Postgres and Testcontainers-backed integration/browser tests)

### Start the app locally

```sh
dotnet tool restore                                       # installs dotnet-ef from dotnet-tools.json
docker compose -f docker/docker-compose.dev.yml up -d db  # Postgres 18 on 127.0.0.1:5432
dotnet run --project src/Plate.Web                        # http://localhost:5130 (migrates and seeds on start)
```

Create a local account (prompts for a password of at least 12 characters, or reads it from stdin when piped):

```sh
dotnet run --project src/Plate.Web -- create-user --email alex@example.test --name Alex
```

To build and run the Docker image locally on `http://localhost:8088` without Cloudflare or HTTPS:

```sh
cp docker/.env.example docker/.env   # set POSTGRES_PASSWORD
mkdir -p keys data
docker compose -f docker/docker-compose.yml -f docker/docker-compose.build.yml -f docker/docker-compose.local.yml up -d --build
```

(If you have registry access, to run the prebuilt `ghcr.io/antoanbg3/plate:main` image instead of building locally, omit `-f docker/docker-compose.build.yml` and `--build`.)

### Tests and checks

Run the full check suite (JavaScript tests, restore, Release build with warnings as errors, Core tests, Web integration tests, and Playwright E2E tests):

```sh
bash tools/check.sh
```

Run individual suites during development:

```sh
node --test tests/js/*.test.cjs
dotnet test tests/Plate.Core.Tests
dotnet test tests/Plate.Web.Tests
dotnet test tests/Plate.Web.Tests --filter "FullyQualifiedName~FeedbackTests"
dotnet test tests/Plate.E2E.Tests
```

Notes on the test environment:

- Docker Desktop must be running for `Plate.Web.Tests` and `Plate.E2E.Tests`; each test class gets its own `postgres:18` database via Testcontainers. If Docker Hub pulls fail with "authentication required", run `docker pull testcontainers/ryuk:0.14.0` once.
- `tests/Plate.E2E.Tests` drives Chromium and WebKit (closest to iOS Safari) at 390 px and 320 px widths, and up to 1280 px for the wide layout, with `Auth:HostCookies=false` over plain HTTP. The first run downloads Playwright's browsers.
- GitHub Actions runs two workflows:
  - [.github/workflows/ci.yml](../.github/workflows/ci.yml) (`Checks`): runs `tools/check.sh` (on nine runners: JavaScript, Core and a build with every analyzer; the Web tests in three parts; the browser tests in Chromium in three and in WebKit in two; not again on a merge whose files are exactly those its pull request passed with), runs `shellcheck` on every tracked `.sh` script, builds the Docker image and runs `tools/smoke-image.sh` against an empty Postgres 18 database under production container limits, publishes that same tested image as `ghcr.io/antoanbg3/plate:main` and `ghcr.io/antoanbg3/plate:sha-<7-char>` on pushes to `main`, and deploys automatically on the self-hosted `wizard` runner (with pre-deploy `pg_dump`, live version verification, and automatic rollback). Supports manual rollback or redeploy via `workflow_dispatch` with `image_tag`.
  - [.github/workflows/dependencies.yml](../.github/workflows/dependencies.yml) (`Dependencies`): scans direct and transitive NuGet packages for known advisories every Monday and when project files change. It stays outside the deploy gate so an unrelated advisory does not block a deploy, while standard `dotnet build` and Docker builds fail on high or critical advisories (`NU1903`, `NU1904`).
- Add a new EF Core migration with:

```sh
dotnet ef migrations add <Name> --project src/Plate.Web --output-dir Data/Migrations
```

## Standalone releases and demo

These are separate from the original host's deployment. Pushing to `main` does not publish either one.

From a clean checkout of a tested commit, run `tools/package-self-host.sh /tmp/plate-release` on a Linux AMD64 Docker host. It builds from tracked source, runs the image smoke test, then writes a compressed archive and `SHA256SUMS`. Test the extracted setup with an empty database. Attach both files to a GitHub Release targeting that commit. The quickstart follows the latest release, so keep both filenames stable.

The [demo](https://antoanbg3.github.io/plate/) is a static example. It shares Plate's styles, logo and selected icons. The sample meals, sets and chart are independent of the app, so check the demo when these screens change. Run `node tools/build-demo.mjs /tmp/plate-demo-site` with a new output directory, then open its `index.html`. The two languages are defined alongside the sample screens in `demo/demo.js`. Its link preview uses the app's `wwwroot/icons/preview.jpg`.

To update GitHub Pages, clone the `gh-pages` branch in a separate directory. Copy only the generated files, including `.nojekyll`, to the root of that branch. Remove any obsolete assets, inspect the diff, commit and push. Never copy a running site's HTML, session data or environment files.

## Food data, localization, and assets

### Food data

On startup, Plate seeds its 93 exercises and imports food sources idempotently (adding only missing rows and filling new columns on existing databases):

- **USDA FoodData Central (CC0):** `src/Plate.Web/Data/Seed/usda-foods.csv` (~8,000 generic foods). Rebuild with `python3 tools/usda/build_usda_subset.py`, which lists the foods its `ZERO_FIBER` rule gives fiber 0, and refresh Bulgarian names (`name_bg`) with `node tools/foods/translate-usda.mjs`.
- **Open Food Facts products and hand-curated foods:** `src/Plate.Web/Data/Seed/bg-foods.csv` holds ~8,970 products sold in Bulgaria from [Open Food Facts](https://world.openfoodfacts.org) (ODbL) plus curated generic entries from `tools/foods/lidl-bakery.csv` (sources and methodology in [tools/foods/lidl-bakery.md](../tools/foods/lidl-bakery.md)), `tools/foods/mixed-drinks.csv` and `tools/foods/common-dishes.csv`. `tests/js/curated-foods.test.cjs` verifies curated rows are never dropped.
- **Common dishes:** `tools/foods/common-dishes.json` holds the recipes of 57 Bulgarian dishes and sweets: raw ingredients in grams by their USDA name, and what the finished dish weighs. To add or correct one, edit it, run `node tools/foods/build-dishes.mjs`, and copy the changed rows of `common-dishes.csv` into `bg-foods.csv`. A database that already has a dish of that Bulgarian name keeps its values, so a correction to a released dish also needs a line in `reference-fixes.csv`.
- **Optional Bulgarian dishes and makers' foods (local only):** Generic dishes compiled from Bulgarian calorie tables and web pages, and products and dishes read from makers', shops' and chains' own pages, belong to their source sites and stay out of the repository in git-ignored `data/bg-dishes.csv`. `docker-compose.yml` mounts `~/docker/plate/data` at `/data` with `Seed__DishesPath=/data/bg-dishes.csv` (`appsettings.Development.json` points at `../../data/bg-dishes.csv`). Without this file, Plate runs cleanly with USDA and `bg-foods.csv` (as in CI and tests).
- **Startup fixups:** `src/Plate.Web/Data/Seed/` also applies `portion-weights.csv` (what a piece or a serving of common foods weighs, each with its source), `reference-fixes.csv` (macro corrections verified by `tools/foods/audit-reference.mjs`), `retired-products.csv` (removing misleading Open Food Facts entries), and `reference-fiber.csv` (fiber for Bulgarian generic foods whose tables have none: 0 for plain meat, fish and dairy, USDA's value for the same dish, bread, fruit or vegetable, and real values for psyllium husk and inulin). Saved recipes then take fiber and saturated fat their ingredients were missing.
- **Everyday words:** `src/Plate.Web/Data/Seed/everyday-foods.csv` says which shared food a bare word means ("хляб", "sugar", "наденица") and which words are too vague for one ("салата", "soup"). It is meant to be read and edited by hand: one food per row, words in both languages separated by `|`, and the food by name (`usda:` or `reference:`). The rules for when it applies are in [SPEC.md](../SPEC.md) 6.1, and `EverydayFoodsTableTests` checks that every USDA name exists and no word is listed twice.

To refresh the Bulgarian food pipeline (requires the `firecrawl` CLI and an OpenRouter key in `OPENROUTER_API_KEY` or `~/.config/plate/openrouter-key`; the scripts print the model they use, `google/gemini-helium` unless `OPENROUTER_MODEL` names another):

```sh
node tools/foods/collect-tables.mjs     # after scraping the two tables (see file header)
node tools/foods/collect-dishes.mjs     # one firecrawl search per line of tools/foods/dishes.txt
node tools/foods/collect-off.mjs        # Open Food Facts search API, one page per second
node tools/foods/merge.mjs              # deduplicates against USDA; writes bg-foods.csv and data/bg-dishes.csv
node tools/foods/add-fiber.mjs          # fills fiber and saturated fat for products by barcode
node tools/foods/translate-products.mjs # English names for products that have none; read them before committing
```

`merge.mjs` leaves the products already in `bg-foods.csv` as they are and adds the new barcodes. Foods collected any other way go in with `add-foods.mjs`: it takes CSVs with the seed's columns, refuses a row with impossible values, a wrong barcode, no source or a food that is already there, and puts Open Food Facts rows in `bg-foods.csv` and all others in the private file:

```sh
node tools/foods/add-foods.mjs --dry-run collected.csv
node tools/foods/add-foods.mjs --private data/bg-dishes.csv collected.csv
```

Afterwards, compare the matcher before and after with [tools/matchbench](../tools/matchbench/README.md): a new product can take the place of a plain food.

Home-cooked dishes are best stored as private recipes (**Food → Recent → Recipes → New recipe**), which calculate exact per-100 g values (including fiber when ingredients provide it) from ingredients and cooked weight.

### Language and theme

Each account selects its language (English or Bulgarian) and theme (dark, light, or match phone) in **Settings → General**. All user-facing strings route through `L["..."]` in views, `LocalText` in C#, and `t("...")` in scripts, with Bulgarian translations in `src/Plate.Web/Resources/strings.bg.json`. `CatalogueTests` and `BulgarianCatalogueTests` fail on missing, orphaned, or non-conforming translations.

To extract new strings and draft Bulgarian translations:

```sh
GYM_WRITE_KEYS=1 dotnet test tests/Plate.Web.Tests --filter CatalogueTests
node tools/i18n/translate.mjs    # drafts missing entries via OpenRouter; review before committing
```

Design tokens live in `src/Plate.Web/wwwroot/css/tokens.css`, component styles in `src/Plate.Web/wwwroot/css/app.css`, and shared animations in `src/Plate.Web/wwwroot/js/motion.js`.

### App icon

The icon source is `tools/icons/icon.svg` (and `tools/icons/favicon.svg` for small sizes). After editing it, re-render the PNGs and bump `CACHE` in `src/Plate.Web/wwwroot/sw.js`:

```sh
cd tools/icons && swift render.swift ../../src/Plate.Web/wwwroot/icons
```
