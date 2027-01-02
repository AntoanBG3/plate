# Hosting and deployment

[Plate](../README.md) · [Documentation](../README.md#documentation)

For a new installation, follow [Self-hosting Plate](self-hosting.md). This guide describes the original deployment on `wizard`. Its Compose file expects an external Docker network named `tunnel` and publishes no host port.

## Configuration

Production configuration comes from environment variables in `docker/.env` (see [docker/.env.example](../docker/.env.example)) and [docker/docker-compose.yml](../docker/docker-compose.yml).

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
- `Seed__DishesPath`: optional path inside the container (`/data/bg-dishes.csv`) for private third-party dishes (see [Food data](development.md#food-data)).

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

Do not place a Cloudflare Access application in front of the entire hostname (expired Access sessions break htmx and offline-queue requests; see [SPEC.md](../SPEC.md) section 9). Protect only `/admin` (see [Admin](administration.md#admin)).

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

This replaces the current database. Verify the dump with the [restore drill](#restore-drill) and keep a separate backup of the current data before proceeding.

```sh
cd ~/docker/plate
docker compose -f docker/docker-compose.yml stop app
docker exec plate-db sh -c 'dropdb -U "$POSTGRES_USER" "$POSTGRES_DB" && createdb -U "$POSTGRES_USER" "$POSTGRES_DB"'
docker run --rm --log-driver none -v /mnt/storage:/mnt/storage:ro alpine cat /mnt/storage/backups/latest/plate-db.dump \
    | docker exec -i plate-db sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-owner'
docker compose -f docker/docker-compose.yml start app
```

**A backup from 2 January 2027 or earlier** needs one step more. Later images begin with a single combined migration, so on that database they stop at startup with "relation already exists". Restore it as above, but in place of the last line start `sha-31ad001` once, the first image with every earlier migration, and then the current one:

```sh
docker pull ghcr.io/antoanbg3/plate:sha-31ad001
docker tag ghcr.io/antoanbg3/plate:sha-31ad001 ghcr.io/antoanbg3/plate:main
docker compose -f docker/docker-compose.yml up -d app    # brings the database up to date; wait until you can sign in
docker pull ghcr.io/antoanbg3/plate:main
docker compose -f docker/docker-compose.yml up -d app
```

If that image is gone, build commit `31ad0019` instead. Databases dumped after that version went live on 2 January need none of this.

### Restore drill

[tools/restore-drill.sh](../tools/restore-drill.sh) verifies backups non-destructively inside a throwaway `postgres:18` container on an internal-only Docker network:

```sh
cd ~/docker/plate
tools/restore-drill.sh                 # live pg_dump + schema and exact row-count match
tools/restore-drill.sh nightly         # latest nightly dump + table/column compatibility check
tools/restore-drill.sh nightly --app   # also boots plate-app with backed-up keys and verifies sign-in
```

With `--app`, the script copies Data Protection keys from the same nightly snapshot, starts the existing `ghcr.io/antoanbg3/plate:main` image on the isolated network with no `.env` secrets (no Telegram or OpenRouter), signs in with a throwaway user, and verifies that the restored app accepts an antiforgery cookie/token minted by the live `https://plate.peychev.uk` instance (confirming the backed-up key ring decrypts live session cookies) without writing any new key. All temporary containers, networks, and files are removed on exit.

### Updating

**Primary path (automated CI/CD):** Pushing to `main` triggers [.github/workflows/ci.yml](../.github/workflows/ci.yml), which runs the image smoke test and all tests (unless the merged pull request already passed them with exactly these files), pushes `ghcr.io/antoanbg3/plate:main` and `ghcr.io/antoanbg3/plate:sha-<7-char>`, and deploys on the self-hosted `wizard` runner with [tools/ci-deploy.sh](../tools/ci-deploy.sh) (taking and verifying a pre-deploy `pg_dump`, tagging the previous image for rollback, bringing up the new image, polling `https://plate.peychev.uk/account/login` for `data-version`, going back to the previous image and Compose file if the containers don't start or the site doesn't serve the new version, sending a notification either way, moving old pre-deploy dumps to the archive and keeping the newest five image tags of each kind). A run whose commit is older than the live one deploys nothing, so two merges close together always end on the newer. To roll back to an earlier image, run the workflow via `workflow_dispatch` with `image_tag` (e.g. `sha-abc1234`).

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
5. Runs [tools/prune-predeploy-dumps.sh](../tools/prune-predeploy-dumps.sh) `--apply` on wizard, keeping the newest 5 pre-deploy dumps and all dumps from the last 30 days, and moving older ones into `~/predeploy-dumps-archive` (never deleting automatically).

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

[docker/Dockerfile](../docker/Dockerfile) pins both .NET images by SHA-256 digest so rebuilds stay reproducible. Dependabot ([.github/dependabot.yml](../.github/dependabot.yml)) opens monthly PRs for Docker digests, NuGet packages, and GitHub Actions. To look up current digests manually:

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
