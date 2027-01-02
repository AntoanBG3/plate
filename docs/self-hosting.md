# Self-hosting Plate

Use a Linux AMD64 Docker host with Compose v2, OpenSSL and a POSIX shell. The [quickstart](https://github.com/AntoanBG3/plate#quickstart) downloads a prebuilt image. You can also clone the repository and run `cd self-host && ./setup.sh` to build it. Both use the same Compose project, so pick one installation directory and keep it. The first run downloads PostgreSQL 18.

From the extracted `plate-self-host` directory, run `./setup.sh`. Wait for <http://localhost:8188/health> to return `ok`. Startup applies migrations and imports the food catalogue. To check startup, use `docker compose logs --tail 40 app`.

Create an account with your own email and name. Enter a password of at least 12 characters when prompted. Plate sends no email.

```sh
docker compose exec app dotnet Plate.Web.dll create-user --email alex@example.test --name Alex
```

Sign in at <http://localhost:8188>. To invite someone else, set up HTTPS first, then run `docker compose exec app dotnet Plate.Web.dll invite create --expires 7d`. Share the single-use link privately. Use the CLI for administration. The web admin area stays off without Cloudflare Access.

## Settings

Run all commands beside `compose.yaml`. Edit the generated `.env` and run `docker compose up -d` to apply changes. Keep this file private. Leave the database password and user IDs in place. If you lose the file, restore it from backup.

- `PLATE_URL` is the address people open. Use HTTP only for localhost. To change the local port, change both `PLATE_PORT` and the port in `PLATE_URL`.
- `PLATE_TIME_ZONE` starts at `UTC`. Set an IANA zone such as `Europe/Sofia` before creating accounts. Existing accounts keep their own settings.
- Set `OFF_CONTACT_EMAIL` to identify your instance to Open Food Facts for online searches and barcode lookups.
- The built-in parser works without a key. Set `OPENROUTER_API_KEY` only if you want to send inputs to external models and accept usage charges.

## HTTPS

Point a domain at a reverse proxy on the same host. Keep the app bound to loopback. With Caddy, a minimal site block is

```
plate.example.org {
    reverse_proxy 127.0.0.1:8188
}
```

Set `PLATE_URL=https://plate.example.org` using your own domain. Use the site root, without a path. Set `PLATE_PROXY` to the proxy IP as seen by the container. For a host proxy on a normal Linux Docker bridge this is typically the gateway printed by

```sh
docker inspect "$(docker compose ps -q app)" --format '{{range .NetworkSettings.Networks}}{{.Gateway}}{{end}}'
```

Trust only that proxy. It must preserve Host and set X-Forwarded-Proto and X-Forwarded-For from the connection. Recheck the address if you recreate the Docker network. Run `docker compose up -d`, check `https://your-domain/health` and sign in through the proxy. The original localhost URL will now be rejected. Register passkeys on the final domain. On iPhone, use Safari → Share → Add to Home Screen.

## Backups and upgrades

Keep a protected copy of `.env`, `state/keys/` and a database dump off the host. The keys protect stored secrets. Avoid copying a running database directory.

```sh
umask 077
docker compose exec -T db pg_dump -U plate -d plate -Fc > plate.dump
docker compose exec -T db pg_restore --list < plate.dump
```

Before upgrading, test a restore on a separate Docker host. Extract the same release there, or check out the same commit, and don't run `setup.sh` yet. Beside `compose.yaml`, put the dump, `.env` and `state/keys/` from the backup. The user with the `PLATE_UID` in `.env` must own the keys. Then load the dump into the new, empty database and start Plate.

```sh
docker compose up -d --wait db
docker compose exec -T db pg_restore --exit-on-error --no-owner -U plate -d plate < plate.dump
./setup.sh
```

`setup.sh` keeps the restored settings and loads the image. Check sign-in and recent logs. To restore over an existing install, first run `docker compose down` and `mv state/db state/db-old`, because `pg_restore` stops at tables that already exist. Delete the old copy once the restored one works.

For an upgrade, verify and extract the next release in a temporary directory. Copy only `compose.yaml`, `setup.sh` and `plate-image.tar` into the current install, then rerun `./setup.sh`. For a source install, update the checkout and rerun the script. Keep the previous version and backup together. A database migration may require restoring the backup to roll back.

**From v1.0.0**, later versions can't upgrade the database directly: they begin with a single combined migration and stop at startup with "relation already exists". Go through commit `31ad0019` first: check it out, put your `.env` and `state/` in its `self-host` directory if they aren't there, and run `./setup.sh`. Once you can sign in, upgrade to the version you want. The same goes for restoring a backup of v1.0.0.
