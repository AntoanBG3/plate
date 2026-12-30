#!/bin/sh
# Install a release or build the checked-out source. Never replace existing credentials.
set -eu
cd "$(dirname "$0")"
docker compose version >/dev/null
if [ ! -f plate-image.tar ] && [ ! -f ../docker/Dockerfile ]; then
    echo 'Missing plate-image.tar. Extract the entire release archive.' >&2
    exit 1
fi
umask 077
if [ ! -f .env ]; then
    if [ -d state/db ] || [ -d state/keys ]; then
        echo 'Found existing data without .env. Restore the matching .env before starting.' >&2
        exit 1
    fi
    password=$(openssl rand -hex 32)
    uid=$(id -u)
    gid=$(id -g)
    if [ "$uid" = 0 ]; then uid=1000; gid=1000; fi
    set -C
    cat >.env <<ENV
POSTGRES_PASSWORD=$password
PLATE_UID=$uid
PLATE_GID=$gid
PLATE_URL=http://localhost:8188
PLATE_PORT=8188
PLATE_TIME_ZONE=UTC
# For an HTTPS reverse proxy, set its IP as seen by the app.
PLATE_PROXY=127.0.0.1
OFF_CONTACT_EMAIL=
OPENROUTER_API_KEY=
ENV
    set +C
fi
if [ ! -d state/keys ]; then
    mkdir -p state/keys
    if [ "$(id -u)" = 0 ]; then chown 1000:1000 state/keys; fi
fi
if [ -f plate-image.tar ]; then
    docker load -i plate-image.tar
else
    docker build --platform linux/amd64 -t plate-self-host:local -f ../docker/Dockerfile ..
fi
docker compose up -d
echo 'Once the login page opens at your PLATE_URL, create your first account:'
echo 'docker compose exec app dotnet Plate.Web.dll create-user --email alex@example.test --name Alex'
