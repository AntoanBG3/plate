#!/usr/bin/env bash
# Populates realistic 4-week demo data into a local Plate database (dev or local Docker stack).
# Safe to re-run at any time: only touches the demo accounts (demo@plate.local and student2@plate.local).
#
# Usage:
#   bash demo/seed-demo.sh          # uses local dev Postgres (plate-dev-db-1) + dotnet run
#   bash demo/seed-demo.sh --local  # uses local production Docker stack (plate-db + plate-app)

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PLATE_REPO="${PLATE_REPO:-/Users/antoanpeychev/projects/homeserver-gym}"

DEMO_EMAIL="demo@plate.local"
DEMO_NAME="Александър"
DEMO_PASS="DemoPlate2026!"

USER2_EMAIL="student2@plate.local"
USER2_NAME="Георги"
USER2_PASS="DemoPlate2026!"

MODE="dev"
if [[ "${1:-}" == "--local" ]]; then
    MODE="local"
elif [[ -n "${1:-}" && "${1:-}" != "--dev" ]]; then
    echo "Usage: $0 [--dev | --local]" >&2
    exit 2
fi

if ! docker info >/dev/null 2>&1; then
    echo "Docker Desktop is not running. Start Docker Desktop first." >&2
    exit 1
fi

create_user_if_missing() {
    local email="$1" name="$2" pass="$3" db_container="$4" db_user="$5" db_name="$6"
    local exists
    exists=$(docker exec "$db_container" psql -U "$db_user" -d "$db_name" -tAc \
        "SELECT 1 FROM \"AspNetUsers\" WHERE lower(\"Email\") = lower('${email}') LIMIT 1;")
    if [[ "$exists" == "1" ]]; then
        echo "Account already exists: ${email}"
        return 0
    fi

    echo "Creating account: ${email}"
    if [[ "$MODE" == "local" ]]; then
        printf '%s\n' "$pass" | docker exec -i plate-app dotnet Plate.Web.dll create-user --email "$email" --name "$name"
    else
        printf '%s\n' "$pass" | dotnet run --project "${PLATE_REPO}/src/Plate.Web" -- create-user --email "$email" --name "$name"
    fi
}

if [[ "$MODE" == "local" ]]; then
    DB_CONTAINER="${DB_CONTAINER:-plate-db}"
    DB_USER="${POSTGRES_USER:-gym}"
    DB_NAME="${POSTGRES_DB:-gym}"
    APP_URL="http://localhost:8088"
else
    DB_CONTAINER="${DB_CONTAINER:-plate-dev-db-1}"
    DB_USER="gym"
    DB_NAME="gym"
    APP_URL="http://localhost:5130"
fi

if ! docker ps --format '{{.Names}}' | grep -qx "$DB_CONTAINER"; then
    echo "Database container '${DB_CONTAINER}' is not running." >&2
    if [[ "$MODE" == "local" ]]; then
        echo "Start it from ${PLATE_REPO}:" >&2
        echo "  docker compose -f docker/docker-compose.yml -f docker/docker-compose.local.yml up -d --build" >&2
    else
        echo "Start it from ${PLATE_REPO}:" >&2
        echo "  docker compose -f docker/docker-compose.dev.yml up -d db" >&2
        echo "  dotnet run --project src/Plate.Web   # once, so migrations & seeds run" >&2
    fi
    exit 1
fi

create_user_if_missing "$DEMO_EMAIL"  "$DEMO_NAME"  "$DEMO_PASS"  "$DB_CONTAINER" "$DB_USER" "$DB_NAME"
create_user_if_missing "$USER2_EMAIL" "$USER2_NAME" "$USER2_PASS" "$DB_CONTAINER" "$DB_USER" "$DB_NAME"

# Mark student2 as onboarded in Bulgarian too so login goes straight to /today during isolation demo.
docker exec "$DB_CONTAINER" psql -v ON_ERROR_STOP=1 -U "$DB_USER" -d "$DB_NAME" -c \
    "UPDATE \"Profiles\" SET \"Language\" = 'Bulgarian', \"Theme\" = 'Light', \"OnboardedAt\" = NOW(), \"ChangelogSeenAt\" = NOW()
     WHERE \"UserId\" = (SELECT \"Id\" FROM \"AspNetUsers\" WHERE lower(\"Email\") = lower('${USER2_EMAIL}') LIMIT 1);" >/dev/null

echo "Seeding 4 weeks of demo workouts, weigh-ins, meals, recipes and estimates..."
docker exec -i "$DB_CONTAINER" psql -v ON_ERROR_STOP=1 -v demo_email="$DEMO_EMAIL" -U "$DB_USER" -d "$DB_NAME" \
    < "${SCRIPT_DIR}/seed-demo.sql"

cat <<EOF

Ready for demo and screenshots!
  URL:       ${APP_URL}
  Main demo: ${DEMO_EMAIL} / ${DEMO_PASS}  (Александър — 4 седмици история)
  Isolation: ${USER2_EMAIL} / ${USER2_PASS}  (Георги — празен акаунт)

Open ${APP_URL}/today and sign in as ${DEMO_EMAIL} to trigger today's live AdaptiveMaintenance calculation.
EOF
