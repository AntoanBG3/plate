#!/bin/bash
# The CI deploy job's work on wizard: pulls the image, dumps the database, starts the new version and waits until the
# live site serves it. Whatever fails, it sends a notification, and once the running stack may have changed it first goes
# back to the previous image and Compose file. The manual fallback, tools/deploy.sh, doesn't use this.
#   IMAGE_TAG         the tag on GHCR to deploy
#   EXPECTED_VERSION  the version the site has to serve; empty when redeploying a tag: any answer will do
#   GHCR_USER, GHCR_TOKEN
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ ! "$IMAGE_TAG" =~ ^[a-zA-Z0-9._-]+$ ]]; then
    echo "Invalid IMAGE_TAG: $IMAGE_TAG" >&2
    exit 1
fi

IMAGE_REF="ghcr.io/antoanbg3/plate:$IMAGE_TAG"
LIVE_REF="ghcr.io/antoanbg3/plate:main"
STACK_DIR="$HOME/docker/plate"
COMPOSE_FILE="$STACK_DIR/docker/docker-compose.yml"
SITE_WAIT=${DEPLOY_WAIT_SECONDS:-300}
work=$(mktemp -d)
export DOCKER_CONFIG="$work/docker-config"
changed=false
previous_image=""
commit=$(git rev-parse HEAD)

# notify deployed|failed [options]: wizard's own script writes the message, the same for every app there, and lists what
# changed since the last deploy.
notify() {
    local command=${DEPLOY_NOTIFY:-$HOME/bin/deploy-notify} event=$1
    shift
    [ ! -x "$command" ] || GH_TOKEN=$GHCR_TOKEN "$command" "$event" Plate "$IMAGE_TAG" --site plate.peychev.uk --commit "$commit" "$@" || true
}

start_stack() { (cd "$STACK_DIR" && docker compose -f docker/docker-compose.yml up -d --no-build); }

# Waits until the site serves the given version, or with "" until it answers. Goes by the clock: a request that hangs
# takes 10 s, and counting tries would outlast the job's own time limit, which leaves no time to roll back.
wait_for_site() {
    local version=$1 deadline=$((SECONDS + SITE_WAIT)) body
    while true; do
        body=$(curl -fsS --max-time 10 https://plate.peychev.uk/account/login 2> /dev/null || true)
        if [ -n "$body" ] && { [ -z "$version" ] || [[ "$body" == *"data-version=\"$version\""* ]]; }; then
            return 0
        fi
        [ "$SECONDS" -lt "$deadline" ] || return 1
        sleep 5
    done
}

roll_back() {
    docker tag "$previous_image" "$LIVE_REF" || return 1
    if [ -f "$work/docker-compose.yml" ]; then
        cp "$work/docker-compose.yml" "$COMPOSE_FILE" || return 1
    fi
    start_stack && wait_for_site ""
}

# Every deploy leaves two tags on wizard, and a tagged image is never pruned. Keeps the newest five of a kind
# (plus the tag from this deploy, in case a rollback or post-rollback deploy uses an older image); older versions
# are still on GHCR.
prune_tags() {
    local repo=$1 prefix=$2 keep=$3 tag old=()
    while read -r tag; do
        [ "$tag" = "$keep" ] || old+=("$repo:$tag")
    done < <(docker images "$repo" --format '{{.Tag}}' | grep "^$prefix" | tail -n +6)
    # Without --force, Docker refuses to remove an image that has no other tag while a container uses it.
    [ "${#old[@]}" -eq 0 ] || docker rmi "${old[@]}" > /dev/null
}

# Runs however the script ends, also when a command fails under `set -e`.
finish() {
    local status=$? outcome
    trap - EXIT
    set +e
    if [ "$status" -ne 0 ]; then
        if [ "$changed" = false ]; then
            outcome="It stopped before the running version was touched."
        elif [ -z "$previous_image" ]; then
            outcome="There was no previous image to go back to. Plate may be down."
        else
            echo "Deploying $IMAGE_REF failed; rolling back." >&2
            if roll_back; then
                outcome="Rolled back to the previous version, and the site answers."
            else
                outcome="The rollback FAILED too. Plate may be down."
            fi
        fi
        echo "$outcome" >&2
        # Only pointed to, not printed: anyone can read this run's log, and the app's log is private.
        echo "The app's log is on wizard: journalctl CONTAINER_NAME=plate-app --since '15 minutes ago' --no-pager -o cat" >&2
        notify failed --outcome "$outcome"
    fi
    rm -rf "$work"
    exit "$status"
}
trap finish EXIT

# Two merges close together each have a run, and the older one can finish last. A redeployed tag is meant to be older.
live_commit=$(docker inspect -f '{{index .Config.Labels "org.opencontainers.image.revision"}}' plate-app 2> /dev/null || true)
if [ -n "$EXPECTED_VERSION" ] && [ -n "$live_commit" ] && [ "$live_commit" != "$commit" ] \
    && git merge-base --is-ancestor HEAD "$live_commit" 2> /dev/null; then
    echo "Newer commit ${live_commit::7} is already live; nothing to deploy. To go back on purpose, run the workflow with image_tag."
    exit 0
fi

mkdir -p "$DOCKER_CONFIG" "$STACK_DIR/docker" "$STACK_DIR/tools" "$STACK_DIR/db" "$STACK_DIR/keys" "$STACK_DIR/data"
echo "$GHCR_TOKEN" | docker login ghcr.io -u "$GHCR_USER" --password-stdin

echo "Pulling $IMAGE_REF"
docker pull "$IMAGE_REF"
if [ -z "$EXPECTED_VERSION" ]; then
    # A tag that was asked for: the checkout is main, not what the image was built from.
    commit=$(docker inspect -f '{{index .Config.Labels "org.opencontainers.image.revision"}}' "$IMAGE_REF" 2> /dev/null || true)
fi

previous_image=$(docker inspect -f '{{.Image}}' plate-app 2> /dev/null || true)
if [ -n "$previous_image" ]; then
    docker tag "$previous_image" "rollback/plate-app:pre-$IMAGE_TAG" || true
fi

if docker ps --format '{{.Names}}' | grep -x plate-db > /dev/null; then
    dump="$HOME/plate-pre-$IMAGE_TAG-$(date +%Y%m%d-%H%M).dump"
    echo "Dumping live database to $dump"
    # The variables expand in the container.
    # shellcheck disable=SC2016
    docker exec plate-db sh -c 'pg_dump -Fc -U "$POSTGRES_USER" "$POSTGRES_DB"' > "$dump"
    docker exec -i plate-db pg_restore --list < "$dump" > /dev/null
fi

if [ -f "$COMPOSE_FILE" ]; then
    cp "$COMPOSE_FILE" "$work/docker-compose.yml"
fi
changed=true
cp docker/docker-compose.yml "$COMPOSE_FILE"
cp tools/prune-predeploy-dumps.sh "$STACK_DIR/tools/prune-predeploy-dumps.sh"
chmod +x "$STACK_DIR/tools/prune-predeploy-dumps.sh"
docker tag "$IMAGE_REF" "$LIVE_REF"
start_stack

# Migrations run at startup, so the site can take a while to answer after Compose returns.
if ! wait_for_site "$EXPECTED_VERSION"; then
    echo "The live site doesn't serve ${EXPECTED_VERSION:-anything} after $SITE_WAIT s." >&2
    exit 1
fi
changed=false

echo "plate.peychev.uk is live on $IMAGE_TAG"
notify deployed
bash "$STACK_DIR/tools/prune-predeploy-dumps.sh" --apply || true
prune_tags ghcr.io/antoanbg3/plate sha- "$IMAGE_TAG" || true
prune_tags rollback/plate-app pre- "pre-$IMAGE_TAG" || true
docker image prune -f --filter "until=168h" > /dev/null 2>&1 || true
