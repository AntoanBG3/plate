# Plate

Self-hosted training and nutrition tracker built as an installable mobile web app, with double-progression workout logging, natural-language food parsing, and adaptive calorie targets.

[![Checks](https://github.com/AntoanBG3/plate/actions/workflows/ci.yml/badge.svg)](https://github.com/AntoanBG3/plate/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

Plate combines gym tracking and evidence-based nutrition targets in a single self-hosted ASP.NET Core and PostgreSQL stack designed for one-handed use on iPhone. Workouts survive poor gym signal through a write-ahead offline queue, food entries accept plain English or Bulgarian text (typed or dictated), meal photos, barcodes, nutrition-label photos, recipes and saved meals, and weekly maintenance calories adapt automatically to your real weight trend. Every account is isolated at the database query-filter level, with no public sign-up, no third-party CDNs, and full CSV data export.

See [SPEC.md](SPEC.md) for the full product and technical specification.

---

## Features

- **Workout logging:** Built-in starter plans (2-, 3-, and 4-day, with an age-aware suggestion), reusable templates, freestyle sessions, 93 seeded exercises plus custom exercises you can edit and delete, a picker that filters by muscle and equipment, in-place set editing, double-progression suggestions with first-time weight hints, last workout's note shown when repeating a template, per-exercise notes and bar-weight overrides, a plate calculator, exercises held for time (planks and your own) with a timer that counts into the set, an optional RPE rating per set (**Settings → Training**), a wake-locked rest timer with a configurable default in **Settings → Training** (0–1800 s, optional per-template override), and an account-scoped offline queue so sets logged without signal are never lost or duplicated.
- **Training analytics:** Per-exercise estimated 1RM (Epley) history, session summaries with new records, and weekly working-set volume per muscle group (primary and secondary) with a shaded 10–20 sets reference band.
- **Food logging:** Five input paths in one tabbed flow:
  - **Type:** Free-form English or Bulgarian text parsed via OpenRouter (or a built-in fallback parser without a key), matched against local food databases and your own usual foods, optionally aided by an OpenRouter decision model and a dedicated estimator for unmatched items, with editable review before saving. A microphone in the text box's corner dictates instead of typing, through an OpenRouter speech-to-text model: stop puts the words in the box to check, send reads them at once. "Photograph the meal" reads a photo of the plate into the same review, with the amounts judged by eye; the photo isn't stored.
  - **Barcode:** Self-hosted WASM barcode scanner (EAN-13, EAN-8, UPC-A, UPC-E) with photo fallback, Open Food Facts API v3 lookup and shared caching, and "Add and scan another" chaining.
  - **Label:** Up to three nutrition-label photos transcribed by a vision model, or the values typed by hand (per 100 g or per 100 ml), with optional barcode sharing.
  - **Search:** Live search across your own foods, shared foods, and USDA FoodData Central, plus on-demand Open Food Facts search, with Bulgarian Latin-to-Cyrillic matching and piece-weight defaults. Results can be narrowed to a category such as drinks or fruit. Several foods can be picked and saved together.
  - **Recent, Saved meals, and Recipes:** Meal-aware recent foods, one-tap saved meals with live macro scaling, and private multi-ingredient recipes with cooked-weight yield calculations.
- **Your foods:** The foods you typed in yourself, in **Settings → Your foods**: add one without logging it, correct its values, or delete it. A food you share for its barcode can be corrected for everyone or no longer shared, and one from another user can be copied and corrected for yourself, or reported. Days already logged keep what they had.
- **Measurements:** Bodyweight and waist for any past day, each of which can be changed or deleted later.
- **Adaptive targets and macros:** EMA trend weight, weekly adaptive maintenance estimate (falling back to NASEM 2023 adult energy equations until about two weeks of logs exist: 5 weigh-ins and food on two days of three), cut/maintain/bulk calorie targets with safety floors, age- and BMI-aware macro ranges (protein minimum and aim, fat floor and ceiling, carbs, fiber, saturated fat, per-meal protein), cut check-ins, optional two-week diet breaks, and per-day target snapshots so historical days never rewrite when your profile changes.
- **Notifications:** A weigh-in reminder at a time and on days you choose, and "Rest over" on a locked phone, through web push. Turned on per device in **Settings → Notifications**; on an iPhone the app has to be on the Home Screen. A card on Today suggests them once. There is nothing to set up on the server.
- **Analysis:** BMI and normal weight range, basal metabolism, a forecast of the day you reach your goal weight from your weigh-ins of the last four weeks, and recommendations by fixed rules, each with the numbers behind it. No AI model takes part.
- **Onboarding and weekly summaries:** First-sign-in AI setup chat (with a plain form fallback) and an optional Monday summary of the previous week written from your numbers.
- **Bilingual, made for a phone and fit for any screen:** Mobile-first, with pages that stand in two columns on a tablet or a computer. Full English and Bulgarian interface (informal "ти", dot decimals with comma input accepted), dark/light/system themes, passkey sign-in (Face ID / Touch ID) alongside passwords, soft delete with Undo, idempotent food-form submissions, and ZIP/CSV export of all account data.
- **Administration and feedback:** Built-in user feedback with screenshots and contextual snapshots, automatic server and browser error capture, Telegram notifications, What's new announcements, an SSH CLI, and a passkey-locked `/admin` web area gated behind Cloudflare Access.

---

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
docs/                    Feedback triage guide, iPhone checklist, performance notes, and open plan items
design-samples/          Scripts that drive the running app for screenshots, motion and timing (dev only, excluded from Docker image)
```

---

## Local development

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pinned in [global.json](global.json))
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

To build and run the production Docker image locally on `http://localhost:8088` without Cloudflare or HTTPS:

```sh
cp docker/.env.example docker/.env   # set POSTGRES_PASSWORD
mkdir -p keys data
docker compose -f docker/docker-compose.yml -f docker/docker-compose.build.yml -f docker/docker-compose.local.yml up -d --build
```

(To run the prebuilt `ghcr.io/antoanbg3/plate:main` image instead of building locally, omit `-f docker/docker-compose.build.yml` and `--build`.)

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
  - [.github/workflows/ci.yml](.github/workflows/ci.yml) (`Checks`): runs `tools/check.sh` (on nine runners: JavaScript, Core and a build with every analyzer; the Web tests in three parts; the browser tests in Chromium in three and in WebKit in two; not again on a merge whose files are exactly those its pull request passed with), runs `shellcheck` on every tracked `.sh` script, builds the Docker image and runs `tools/smoke-image.sh` against an empty Postgres 18 database under production container limits, publishes that same tested image as `ghcr.io/antoanbg3/plate:main` and `ghcr.io/antoanbg3/plate:sha-<7-char>` on pushes to `main`, and deploys automatically on the self-hosted `wizard` runner (with pre-deploy `pg_dump`, live version verification, and automatic rollback). Supports manual rollback or redeploy via `workflow_dispatch` with `image_tag`.
  - [.github/workflows/dependencies.yml](.github/workflows/dependencies.yml) (`Dependencies`): scans direct and transitive NuGet packages for known advisories every Monday and when project files change. It stays outside the deploy gate so an unrelated advisory does not block a deploy, while standard `dotnet build` and Docker builds fail on high or critical advisories (`NU1903`, `NU1904`).
- Add a new EF Core migration with:

```sh
dotnet ef migrations add <Name> --project src/Plate.Web --output-dir Data/Migrations
```

---

## Configuration

Production configuration comes from environment variables in `docker/.env` (see [docker/.env.example](docker/.env.example)) and [docker/docker-compose.yml](docker/docker-compose.yml).

| Variable | Required | Default | Purpose |
|---|---|---|---|
| `POSTGRES_DB` | Yes | `gym` | PostgreSQL database name |
| `POSTGRES_USER` | Yes | `gym` | PostgreSQL role name |
| `POSTGRES_PASSWORD` | Yes | — | Database password (`openssl rand -base64 32 \| tr -d '/+='`) |
| `OPENROUTER_API_KEY` | No | — | OpenRouter API key for AI tasks; a key saved in `/admin/ai` overrides this. Without a key, food parsing uses a built-in fallback parser and optional AI features stay off. |
| `OPENROUTER_MODEL` | No | `meta/muse-ember` | Default parser model until a model is chosen in `/admin/ai` or the CLI |
| `OFF_CONTACT_EMAIL` | Recommended | — | Contact address included in the `User-Agent` header for Open Food Facts API v3 |
| `CSP_ENFORCE` | No | `false` | Sends Content-Security-Policy in report-only mode when `false`; set to `true` once logs show no violations |
| `TELEGRAM_BOT_TOKEN` | No | — | Telegram bot token for feedback, error, unlock, key-change, and invite alerts |
| `TELEGRAM_CHAT_ID` | No | — | Telegram chat ID receiving alerts |
| `DAILY_TOTALS` | No | `true` | Anonymous totals per day (features used, errors, outside calls, AI cost), shown by `admin totals` and under Admin → System; `false` stops counting |
| `SLOW_REQUEST_APP_MS` | No | `1000` | Log a request that takes at least this long; `0` turns it off |
| `SLOW_REQUEST_DB_MS` | No | `500` | Log a request whose queries take at least this long together; `0` turns it off |
| `SLOW_REQUEST_AI_MS` | No | `20000` | Instead of `SLOW_REQUEST_APP_MS` for requests that wait for an AI model |
| `CF_ACCESS_TEAM_DOMAIN` | For `/admin` | — | Cloudflare Zero Trust team domain (`<team>.cloudflareaccess.com`) |
| `CF_ACCESS_AUD` | For `/admin` | — | Cloudflare Access Application Audience (AUD) tag for `/admin` |

Additional settings configured in `docker/docker-compose.yml` for your own domain and proxy:

- `AllowedHosts`: semicolon-separated hostnames (`plate.peychev.uk;localhost`).
- `Passkeys__ServerDomain`: WebAuthn relying party domain (`plate.peychev.uk`). Changing this invalidates existing passkeys.
- `ReverseProxy__KnownProxies`: IP address of the trusted reverse proxy (`172.30.0.10` for `cloudflared` on the `tunnel` network) so `CF-Connecting-IP` and `X-Forwarded-Proto` are trusted for rate limiting and secure cookies.
- `Seed__DishesPath`: optional path inside the container (`/data/bg-dishes.csv`) for private third-party dishes (see [Food data](#food-data)).

---

## Deploying on wizard

In production, the stack lives at `~/docker/plate` on the Ubuntu home server "wizard", served at `https://plate.peychev.uk` through its Cloudflare Tunnel. Persistent state uses bind mounts next to the checkout (`~/docker/plate/db`, `~/docker/plate/keys`, and `~/docker/plate/data`) rather than Docker named volumes so the nightly host backup covers everything.

### First time

Copy the repository from the Mac. The `P` filters protect server-side state from `--delete` (a `.gitignore` filter alone does not prevent `rsync --delete` from removing `keys/` or `db/`):

```sh
rsync -av --delete --filter='P /db/' --filter='P /keys/' --filter='P /data/' --filter='P /docker/.env' \
    --filter=':- .gitignore' --exclude .git ~/Projects/services/plate/ wizard:docker/plate/
```

If you maintain the optional private dishes file (`data/bg-dishes.csv`), copy it once with `scp` into `~/docker/plate/data/`.

On wizard:

```sh
cd ~/docker/plate
mkdir -p keys data                           # create before first start so uid 1000 owns them
cp docker/.env.example docker/.env           # fill in POSTGRES_PASSWORD and optional settings
openssl rand -base64 32 | tr -d '/+='        # generate POSTGRES_PASSWORD
docker compose -f docker/docker-compose.yml up -d
```

To build the image directly on wizard instead of pulling from GHCR, set `APP_VERSION=<sha>`, add `-f docker/docker-compose.build.yml --build` and run `docker builder prune -f` afterwards to keep SDK cache off the boot SSD.

Lock down the Data Protection keys directory (the keys can sign authentication cookies and decrypt the stored OpenRouter API key):

```sh
sudo chown -R 1000:1000 ~/docker/plate/keys
sudo chmod 700 ~/docker/plate/keys
```

Keep the nightly backup destinations private as well, since they include `keys/`.

The `app` container joins the external `tunnel` network, publishes no host port, runs as `1000:1000` with a read-only root filesystem, `tmpfs` `/tmp`, all Linux capabilities dropped, and `no-new-privileges`.

### Cloudflare

In the Cloudflare Zero Trust dashboard, add a public hostname to the `wizard` tunnel:

- `plate.peychev.uk` → `http://plate-app:8080`

Do not place a Cloudflare Access application in front of the entire hostname (expired Access sessions break htmx and offline-queue requests; see [SPEC.md](SPEC.md) section 9). Protect only `/admin` (see [Admin](#admin)).

The app previously lived at `gym.peychev.uk` (until 2026-11-09). Keep a proxied DNS record and a Redirect Rule forwarding every request from `gym.peychev.uk` to `https://plate.peychev.uk` with path and query preserved. Passkeys created on the old domain do not carry over; users sign in with their password once and register a new passkey.

In Cloudflare zone settings for `plate.peychev.uk`:

- **Speed → Optimization:** disable Rocket Loader.
- **Scrape Shield:** disable Email Address Obfuscation.
- **Web Analytics:** disable automatic script injection (each injected script is blocked by CSP).
- **Caching → Configuration:** set Browser Cache TTL to "Respect Existing Headers".

After the first deploy, verify host routing:

```sh
curl -s -o /dev/null -w "%{http_code}\n" https://plate.peychev.uk/account/login
```

It must return `200`; `400` indicates the tunnel is forwarding a `Host` header not listed in `AllowedHosts`.

### Content Security Policy

Plate starts with CSP in report-only mode (`CSP_ENFORCE=false`) and logs violations to `/csp-report`:

```sh
docker logs plate-app 2>&1 | grep "CSP violation"
```

Once a few days of normal use on real phones produce no violations, set `CSP_ENFORCE=true` in `docker/.env` and restart:

```sh
docker compose -f docker/docker-compose.yml up -d
```

### Backups

Make two edits (with `sudo`) to `/usr/local/bin/homeserver-backup`:

1. Add a PostgreSQL custom-format dump and archive check after the Nextcloud dump:

```bash
# Plate database
docker exec plate-db sh -c 'pg_dump -Fc -U "$POSTGRES_USER" "$POSTGRES_DB"' \
    > "$SNAP/plate-db.dump.tmp" || fail "Plate database dump failed"
docker exec -i plate-db pg_restore --list < "$SNAP/plate-db.dump.tmp" > /dev/null \
    || fail "Plate database dump is unreadable"
mv "$SNAP/plate-db.dump.tmp" "$SNAP/plate-db.dump"
```

2. Add `--exclude=plate/db/` to the `rsync` command next to `--exclude=nextcloud/db_data/`. File copies of a running Postgres data directory are not crash-consistent; the custom dump is. `keys/`, `data/`, and `docker/.env` remain in the `rsync` snapshot so restores preserve active sessions and stored settings.

### Restoring from a backup

```sh
cd ~/docker/plate
docker compose -f docker/docker-compose.yml stop app
docker exec plate-db sh -c 'dropdb -U "$POSTGRES_USER" "$POSTGRES_DB" && createdb -U "$POSTGRES_USER" "$POSTGRES_DB"'
docker run --rm --log-driver none -v /mnt/storage:/mnt/storage:ro alpine cat /mnt/storage/backups/latest/plate-db.dump \
    | docker exec -i plate-db sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-owner'
docker compose -f docker/docker-compose.yml start app
```

### Restore drill

[tools/restore-drill.sh](tools/restore-drill.sh) verifies backups non-destructively inside a throwaway `postgres:18` container on an internal-only Docker network:

```sh
cd ~/docker/plate
tools/restore-drill.sh                 # live pg_dump + schema and exact row-count match
tools/restore-drill.sh nightly         # latest nightly dump + table/column compatibility check
tools/restore-drill.sh nightly --app   # also boots plate-app with backed-up keys and verifies sign-in
```

With `--app`, the script copies Data Protection keys from the same nightly snapshot, starts the existing `ghcr.io/antoanbg3/plate:main` image on the isolated network with no `.env` secrets (no Telegram or OpenRouter), signs in with a throwaway user, and verifies that the restored app accepts an antiforgery cookie/token minted by the live `https://plate.peychev.uk` instance (confirming the backed-up key ring decrypts live session cookies) without writing any new key. All temporary containers, networks, and files are removed on exit.

### Updating

**Primary path (automated CI/CD):** Pushing to `main` triggers [.github/workflows/ci.yml](.github/workflows/ci.yml), which runs the image smoke test and all tests (unless the merged pull request already passed them with exactly these files), pushes `ghcr.io/antoanbg3/plate:main` and `ghcr.io/antoanbg3/plate:sha-<7-char>`, and deploys on the self-hosted `wizard` runner with [tools/ci-deploy.sh](tools/ci-deploy.sh) (taking and verifying a pre-deploy `pg_dump`, tagging the previous image for rollback, bringing up the new image, polling `https://plate.peychev.uk/account/login` for `data-version`, going back to the previous image and Compose file if the containers don't start or the site doesn't serve the new version, sending a notification either way, moving old pre-deploy dumps to the archive and keeping the newest five image tags of each kind). A run whose commit is older than the live one deploys nothing, so two merges close together always end on the newer. To roll back to an earlier image, run the workflow via `workflow_dispatch` with `image_tag` (e.g. `sha-abc1234`).

The repository is public and the runner is on the home server, so two things keep other people's code off it. GitHub holds every workflow run of an outside contributor until it is approved. The runner itself refuses any job that isn't a push to `main` or a manual or scheduled run on `main`: `ACTIONS_RUNNER_HOOK_JOB_STARTED` in `~/actions-runner/plate/.env` names the script that checks this before a job starts. Set both up again if the runner is ever registered anew. Run logs are public too, so the deploy never prints the app's log.

**Manual fallback (direct from Mac):** If GitHub Actions or GHCR is unavailable, deploy from a clean `main` branch with `tools/deploy.sh`, which builds on wizard using `docker-compose.yml` + `docker-compose.build.yml`:

```sh
tools/deploy.sh --dry-run   # preview rsync changes without touching wizard
tools/deploy.sh             # check CI, run local checks, dump DB, sync, build, wait for live version
tools/deploy.sh --skip-ci   # bypass the GitHub CI check (e.g. GitHub outage)
```

What `tools/deploy.sh` does:

1. Queries GitHub Actions (`gh`) for the `ci.yml` run on the exact commit being deployed. A failed or cancelled run aborts the deploy; an in-progress run is waited on after local checks finish.
2. Runs the full local `bash tools/check.sh` gate.
3. Dumps the live database to `~/plate-pre-<commit>-<time>.dump` on wizard and validates it with `pg_restore --list`.
4. Syncs the checkout, builds with `APP_VERSION=<short-sha>` via `docker-compose.yml` + `docker-compose.build.yml`, prunes the Docker build cache, and polls `https://plate.peychev.uk/account/login` until `data-version` matches the new commit.
5. Runs [tools/prune-predeploy-dumps.sh](tools/prune-predeploy-dumps.sh) `--apply` on wizard, keeping the newest 5 pre-deploy dumps and all dumps from the last 30 days, and moving older ones into `~/predeploy-dumps-archive` (never deleting automatically).

To inspect and clean the dump archive manually:

```sh
ssh wizard 'ls -la ~/predeploy-dumps-archive'
ssh wizard 'rm ~/predeploy-dumps-archive/*.dump'
```

Migrations run automatically on startup. Soft-deleted food entries, sets, and exercises are retained for 24 hours (for Undo) before hourly purging; rolling back the `AddSoftDelete` migration would restore recently deleted rows, so restore from the pre-deploy dump instead of reverting it.

To measure deploy downtime from a second terminal while `tools/deploy.sh` runs:

```sh
node tools/perf/deploy-probe.mjs --out /private/tmp/deploy-probe.json --ssh wizard
```

### Deploying from anywhere

Outside the home LAN, `ssh wizard` routes through the Cloudflare Tunnel. Add a `Match` block above `Host wizard` in `~/.ssh/config` (requires `brew install cloudflared` and a self-hosted Cloudflare Access SSH hostname on the `wizard` tunnel):

```sshconfig
Match host wizard exec "! /usr/bin/nc -z -G 2 <wizard's LAN address> 22 >/dev/null 2>&1"
    HostName <ssh hostname on the tunnel>
    HostKeyAlias <wizard's LAN address>
    ProxyCommand /opt/homebrew/bin/cloudflared access ssh --hostname %h
```

The first connection (and each time the Access session expires) opens a browser for Cloudflare Access authentication; SSH login remains key-based.

### Updating base images

[docker/Dockerfile](docker/Dockerfile) pins both .NET images by SHA-256 digest so rebuilds stay reproducible. Dependabot ([.github/dependabot.yml](.github/dependabot.yml)) opens monthly PRs for Docker digests, NuGet packages, and GitHub Actions. To look up current digests manually:

```sh
docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:10.0 --format '{{json .Manifest.Digest}}'
docker buildx imagetools inspect mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra --format '{{json .Manifest.Digest}}'
```

PostgreSQL uses the floating `postgres:18` tag so wizard's nightly `~/bin/container-update` pulls minor patch releases.

### Memory limits

Both containers start with `mem_limit: 256m`, and `plate-app` runs with `cpus: "1.0"` and workstation non-concurrent GC (one heap, avoiding ~200 MB server-GC overhead on 4 cores). Check `docker logs plate-app | grep "GC:"` to confirm the runtime GC mode, monitor peaks in Beszel, and adjust `mem_limit` in `docker/docker-compose.yml` to roughly twice peak usage. `cpu_shares: 8192` lets both containers win CPU over test and build containers on the same server, and `mem_reservation` (192 MB for the app, 64 MB for the database) keeps that much of their memory out of swap. The reservations only hold while those of all containers add up to less than the 512 MB `MemoryLow` of `system.slice` on wizard.

### Host and disk checks

Run periodic SMART and backup checks on wizard (`sda` is the boot SSD holding `~/docker/plate/db` and `keys`; `sdb` is the backup HDD at `/mnt/storage`):

```sh
sudo smartctl -H -A /dev/sda
sudo smartctl -H -A /dev/sdb
sudo smartctl -l error /dev/sda
sudo tail -5 /mnt/storage/backups/backup.log
```

On the backup PC, confirm the latest pulled archive matches the date printed by `ssh wizard ~/bin/export-latest-backup name` and contains the database dump (`tar -tzf <archive> | grep plate-db.dump`).

---

## Administration, AI, and CLI

### Users and invites

Public registration is disabled and Plate never sends email. Accounts are created either through single-use invite links (created in **Admin → Invites** or via CLI) or directly with `create-user`:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite create --note "Ivan from the gym" --expires 7d
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite list --all
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite revoke <id>
```

Invite links (`https://plate.peychev.uk/join/<token>`) are shown once (only a SHA-256 hash is stored), expire in 1–30 days (default 7), and cap at 5 open invites at a time. Each redemption is audited and sends a Telegram alert when configured.

Account management over SSH:

```sh
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll create-user --email alex@example.com --name "Alex"
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll reset-password --email alex@example.com
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll delete-user --email alex@example.com
```

- Passwords require at least 12 characters. Five failed attempts lock the account for 15 minutes, alongside per-IP (10 / 5 min) and global (30 / 15 min) login rate limits. Failed attempts log under `Failed sign-in`.
- `reset-password` (over SSH, required for `Dev` accounts) and single-use 24-hour reset links from **Admin → Users** (for non-`Dev` accounts) clear lockouts and rotate the security stamp (signing out all sessions); existing passkeys remain valid. Reset links show the account's email so users who forgot both username and password can recover their account without email infrastructure.
- **Admin → Users → Edit or delete** changes the name and email of a non-`Dev` account, or deletes it like `delete-user`, after its email is typed again.
- `delete-user` prompts to re-enter the email (or accepts `--yes`), refuses to remove the last `Dev` account, deletes all user-owned rows, and preserves shared foods and audit logs.
- On first sign-in, accounts land on `/welcome` for the setup chat (or plain form if AI onboarding is off); it can be re-run later from **Settings**.
- Users can register Face ID / Touch ID passkeys under **Settings → Sign-in & security**.

### Admin

The web admin area at `/admin` (**Settings → Admin**) has five tabs: **Inbox** (reports, meals rated down and errors that wait for an answer, answered there with Undo), **Food** (corrections to shared foods, parse runs, which can be read again with today's models, suggested foods that get swapped, label scans), **People** (accounts, one-time password reset links for non-`Dev` accounts, invites), **AI** (spending, models with their correction rates, also before and after a change, reasoning effort, trying a model on saved meals, the key) and **System** (use of the app, open errors and those new in the running version, outside services, What's new entries, the audit log, Lock now). On a wide screen, what you open stands beside its list. Accounts without the `Dev` role receive `404`.

Access requires all three layers:

1. **`Dev` role** (CLI only):

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll role grant dev --email you@example.com
ssh wizard docker exec plate-app dotnet Plate.Web.dll role list
```

   A grant applies to active sessions within 5 minutes (or immediately on sign-in); `role revoke dev` closes access immediately.

2. **Cloudflare Access on `/admin`:** Create a self-hosted Access application in Zero Trust for hostname `plate.peychev.uk`, path `admin`, one-month session duration, allowing only your email with One-time PIN login. Add the team domain and Application Audience (AUD) tag to `~/docker/plate/docker/.env`:

```sh
CF_ACCESS_TEAM_DOMAIN=<team>.cloudflareaccess.com
CF_ACCESS_AUD=<aud-tag>
```

   Restart with `docker compose -f docker/docker-compose.yml up -d`. Plate validates `Cf-Access-Jwt-Assertion` itself and disables `/admin` in Production until both variables are set. Verify that `curl -sI https://plate.peychev.uk/admin` redirects to Cloudflare Access.

3. **Passkey unlock:** `/admin/unlock` requires user-verified Face ID / Touch ID from one of your account's passkeys. **Admin** in the top bar of Settings asks for it at the tap. The unlock lasts 12 hours after the last admin page (7 days maximum), sends a Telegram notice, and ends on Lock now, log out, or password change. Changing the key, reset links, account changes, invites and downloads ask for a passkey again unless one was used in the last 10 minutes. If the Cloudflare Access login does not return to the installed home-screen app on iOS, open `https://plate.peychev.uk/admin` in Safari.

### AI models, label photos and voice input

Save an [OpenRouter](https://openrouter.ai/keys) API key in `/admin/ai` (stored encrypted via Data Protection, shared across accounts) or set `OPENROUTER_API_KEY` in `docker/.env`. Each AI task has its own model (and reasoning effort for chat tasks):

- **Food parser (`parser`):** Extracts foods, amounts, and preparation from text (default `meta/muse-ember` or `OPENROUTER_MODEL`). Also used for shortening matched food names.
- **Food matcher (`matcher`):** OpenRouter decision model choosing among shortlisted database foods (default `google/gemini-decision-2`; `off` leaves the deterministic database ranking; `docker logs plate-app | grep "Jev "`).
- **Food estimator (`estimator`):** Estimates per-100 g values for unmatched items using the closest database rows as reference (default `google/gemini-helium`; `off` keeps the parser's own guesses; `docker logs plate-app | grep "Food estimator"`).
- **Setup chat (`onboarding`) & Weekly summary (`weekly`):** Chat models for `/welcome` and the Monday summary on Today (defaults `google/gemini-helium` and `openai/gpt-6-luna`; `off` leaves the plain form or disables summaries).
- **Label reader (`label`):** Vision model transcribing up to three nutrition-label photos into the manual food form (default `google/gemini-helium`; `off` hides the feature). Labels per 100 ml create ml-based foods. Photos are retained for 30 days (inspectable in **Admin → Labels** or `feedback labels --edited`) and scan metadata for 180 days. Re-render the bundled test sample with `tools/labels/make-sample.sh`.
- **Meal photos (`photo`):** Vision model naming the foods on a photo of a meal and judging their grams, for the same review as typed text (default `google/gemini-helium`; `off` hides the button). Photos are never stored. `ai test photo` checks that a model takes pictures, not how well it judges a plate.
- **Voice input (`transcriber`):** Speech-to-text model behind the microphone on the Type tab (default `microsoft/mai-transcribe-2.5`, $0.10 an hour of audio; `off` hides the microphone). The browser sends up to a minute of 16 kHz mono WAV; recordings are never stored. The picker lists every OpenRouter speech-to-text model with its price per minute of audio (or per million tokens); pick one that lists Bulgarian.

Manage AI settings and audit logs from the CLI:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai show
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll ai set-key
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model matcher off
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model label google/gemini-helium
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-effort parser low
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test label
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test photo
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test transcriber
ssh wizard docker exec plate-app dotnet Plate.Web.dll admin audit --since 30d
```

`ai set-key` reads the key from stdin (never as a CLI argument) to keep it out of shell history and process listings.

### Feedback

Users can submit reports and screenshots from **Settings → Send feedback**, rate food parsing on **Check foods**, and trigger contextual "Report" links on barcode results, progression suggestions, maintenance estimates, and AI food entries. Unhandled server and browser errors are recorded automatically.

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback digest
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback show 12
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback status 12 fixed --reply "Fixed, thanks." --version abc1234
```

See [docs/feedback-triage.md](docs/feedback-triage.md) for the complete triage workflow. When `TELEGRAM_BOT_TOKEN` and `TELEGRAM_CHAT_ID` are set, new reports and new error fingerprints send a brief Telegram alert (ID, reporter name, kind, area, and first 80 characters only).

### CLI reference

All commands run via `dotnet Plate.Web.dll <command>` (locally: `dotnet run --project src/Plate.Web -- <command>`; on wizard: `ssh wizard docker exec plate-app dotnet Plate.Web.dll <command>`). CLI logs go to stderr so stdout can be piped.

| Command | Summary |
|---|---|
| `create-user --email <email> --name <name>` | Create an account (reads password from prompt or stdin) |
| `reset-password --email <email>` | Set a new password, clear lockouts, sign out sessions |
| `delete-user --email <email> [--yes]` | Permanently delete an account and all its owned data |
| `invite create\|list\|revoke` | Create (`--note`, `--expires 7d`), list (`--all`), or revoke single-use invite links |
| `role grant\|revoke dev --email <email>` / `role list` | Manage the `Dev` admin role |
| `ai show\|set-model\|set-effort\|set-key\|clear-key\|test [label\|photo\|transcriber]` | Inspect, configure, and test the OpenRouter key, models, and reasoning effort |
| `admin audit [--since 30d] [--json]` | View the admin audit log |
| `admin totals [--days 30] [--json]` | Show the anonymous daily totals |
| `admin fill-categories` | Get the category of products scanned before foods had one |
| `admin refresh-barcode <code>` | Fetch a scanned product from Open Food Facts again |
| `admin warm-names` | Translate the food names that have no Bulgarian or English one yet |
| `feedback digest\|list\|show\|attachment\|status` | Read and respond to user feedback reports and screenshots |
| `feedback swaps` | List suggested foods that were saved as another one, the most frequent first |
| `feedback parses\|eval\|parsebench\|matchbench\|pilot` | Inspect parse runs, replay evaluations, and run parser/matcher/pilot benchmarks |
| `feedback labels\|label\|label-photo` | Inspect label-photo scans and extract stored photos |
| `feedback errors` | List recorded server and browser error groups |
| `feedback changelog add\|list\|remove` | Manage What's new announcements shown on Today |

Running the CLI inside `plate-app` spawns a second .NET process sharing the 256 MB memory limit. If `docker stats plate-app` shows memory close to the cap, run a one-off container instead:

```sh
ssh wizard "cd ~/docker/plate && docker compose -f docker/docker-compose.yml run --rm --no-deps app feedback digest"
```

---

## Food data, localization, and assets

### Food data

On startup, Plate seeds its 93 exercises and imports food sources idempotently (adding only missing rows and filling new columns on existing databases):

- **USDA FoodData Central (CC0):** `src/Plate.Web/Data/Seed/usda-foods.csv` (~8,000 generic foods). Rebuild with `python3 tools/usda/build_usda_subset.py`, which lists the foods its `ZERO_FIBER` rule gives fiber 0, and refresh Bulgarian names (`name_bg`) with `node tools/foods/translate-usda.mjs`.
- **Open Food Facts products and hand-curated foods:** `src/Plate.Web/Data/Seed/bg-foods.csv` holds ~8,970 products sold in Bulgaria from [Open Food Facts](https://world.openfoodfacts.org) (ODbL) plus curated generic entries from `tools/foods/lidl-bakery.csv` (sources and methodology in [tools/foods/lidl-bakery.md](tools/foods/lidl-bakery.md)) and `tools/foods/mixed-drinks.csv`. `tests/js/curated-foods.test.cjs` verifies curated rows are never dropped.
- **Optional Bulgarian dishes and makers' foods (local only):** Generic dishes compiled from Bulgarian calorie tables and web pages, and products and dishes read from makers', shops' and chains' own pages, belong to their source sites and stay out of the repository in git-ignored `data/bg-dishes.csv`. `docker-compose.yml` mounts `~/docker/plate/data` at `/data` with `Seed__DishesPath=/data/bg-dishes.csv` (`appsettings.Development.json` points at `../../data/bg-dishes.csv`). Without this file, Plate runs cleanly with USDA and `bg-foods.csv` (as in CI and tests).
- **Startup fixups:** `src/Plate.Web/Data/Seed/` also applies `portion-weights.csv` (what a piece or a serving of common foods weighs, each with its source), `reference-fixes.csv` (macro corrections verified by `tools/foods/audit-reference.mjs`), `retired-products.csv` (removing misleading Open Food Facts entries), and `reference-fiber.csv` (fiber for Bulgarian generic foods whose tables have none: 0 for plain meat, fish and dairy, USDA's value for the same dish, bread, fruit or vegetable, and real values for psyllium husk and inulin). Saved recipes then take fiber and saturated fat their ingredients were missing.
- **Everyday words:** `src/Plate.Web/Data/Seed/everyday-foods.csv` says which shared food a bare word means ("хляб", "sugar", "наденица") and which words are too vague for one ("салата", "soup"). It is meant to be read and edited by hand: one food per row, words in both languages separated by `|`, and the food by name (`usda:` or `reference:`). The rules for when it applies are in [SPEC.md](SPEC.md) 6.1, and `EverydayFoodsTableTests` checks that every USDA name exists and no word is listed twice.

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

Afterwards, compare the matcher before and after with [tools/matchbench](tools/matchbench/README.md): a new product can take the place of a plain food.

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

---

## Installing on iPhone

1. Open `https://plate.peychev.uk` in Safari and sign in.
2. Tap **Share** (under `⋯` next to the address bar on iOS 26), then **Add to Home Screen** → **Add**.
3. Launch Plate from the home-screen icon. Sign-in cookies last 30 days and renew sliding with use (iOS keeps home-screen app storage separate from Safari, so a fresh sign-in may be needed once after installing).

**Settings → Add to Home Screen** also shows tailored install instructions for Safari, other iOS browsers, Android, and desktop.

### Data export and offline safety

- **Export:** **Settings → Export all data** downloads a ZIP of CSV files readable in Excel or Numbers, covering workouts, sets, exercise notes and bar overrides, weigh-ins and waist measurements, food logs, private foods, saved meals, recipes, nutrition target history, food-request receipts, usual foods, parse runs, an unfinished setup chat, feedback reports, label scans (without photos), AI call logs, and profile preferences.
- **Offline resilience:** Pending workout sets and feedback reports are queued per account in `localStorage` (falling back to in-memory with a warning if storage is unavailable) and retried automatically on reconnect, foregrounding, and a 15-second timer. Finishing a workout first sends its queued sets. Food submission forms carry single-use request IDs so retrying after a dropped connection never duplicates entries, and Check foods reviews can be reloaded or returned to without triggering another LLM call.

---

## Documentation

- [SPEC.md](SPEC.md) — Full product specification, data model, calculation rules, security model, and build phases
- [AGENTS.md](AGENTS.md) — Repository conventions, commands, and engineering rules
- [docs/feedback-triage.md](docs/feedback-triage.md) — Production feedback, error, and evaluation triage workflow
- [docs/iphone-checklist.md](docs/iphone-checklist.md) — What to check by hand on an iPhone
- [docs/plans/2026-11-05-performance-plan.md](docs/plans/2026-11-05-performance-plan.md) — Open reliability items and recovery procedures
- [tools/matchbench/README.md](tools/matchbench/README.md) — Food matcher benchmark corpora and offline evaluation
- [tools/perf/README.md](tools/perf/README.md) — Local performance stack and probes
- [tools/foods/lidl-bakery.md](tools/foods/lidl-bakery.md) — Sources and estimation method for curated Lidl Bulgaria bakery items
- [design-samples/README.md](design-samples/README.md) — Screenshot, motion and timing scripts

---

## Licences

The code, documentation, and data compiled for this project are licensed under the MIT License ([LICENSE](LICENSE)), with the following exceptions that retain their own terms:

- `src/Plate.Web/Data/Seed/usda-foods.csv`: sourced from USDA FoodData Central (public domain, CC0). The Bulgarian names added to it are covered by [LICENSE](LICENSE).
- `product` rows in `src/Plate.Web/Data/Seed/bg-foods.csv`, the corrections to them in `product-name-fixes.csv` and `retired-products.csv`, and the rows of `portion-weights.csv` that cite it: sourced from [Open Food Facts](https://world.openfoodfacts.org), © Open Food Facts contributors, available under the [Open Database License (ODbL 1.0)](https://opendatacommons.org/licenses/odbl/1-0/). Any database derived from them remains under the ODbL. The app says so at the bottom of Settings, and `NOTICE.txt` beside the files goes into the Docker image with them.
- `generic` rows in `src/Plate.Web/Data/Seed/bg-foods.csv` (from `tools/foods/lidl-bakery.csv` and `tools/foods/mixed-drinks.csv`): this project's own compilation, covered by [LICENSE](LICENSE). Dishes compiled from third-party Bulgarian tables are not distributed in this repository.
- Vendored front-end libraries in `src/Plate.Web/wwwroot/lib` (each with its licence file alongside it): htmx (Zero-Clause BSD), Chart.js (MIT), `barcode-detector` and `zxing-wasm` (MIT), and the Fira Sans font (SIL Open Font License 1.1).
