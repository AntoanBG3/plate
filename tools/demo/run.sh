#!/usr/bin/env bash
# Starts the diploma version on http://localhost:5130 with demo data, and applies code changes while it runs.
# Every start puts the demo accounts back to four weeks of data ending today; --reset also drops the local database.
#
# Usage: bash tools/demo/run.sh [--reset] [--prepare]
#   --prepare only fills the database and doesn't start the app. PLATE_DEMO_DATABASE names another database to use.
set -euo pipefail
cd "$(dirname "$0")/../.."

database=${PLATE_DEMO_DATABASE:-plate_diploma} # the default is the one in src/Plate.Web/appsettings.Development.json
if [ -n "${PLATE_DEMO_DATABASE:-}" ]; then
    export ConnectionStrings__Default="Host=localhost;Port=5432;Database=$database;Username=gym;Password=gym-dev-only"
fi
password='DemoPlate2026!'

reset=false
prepare=false
for option in "$@"; do
    case "$option" in
        --reset) reset=true ;;
        --prepare) prepare=true ;;
        *) echo "Usage: bash tools/demo/run.sh [--reset] [--prepare]" >&2; exit 2 ;;
    esac
done

docker info > /dev/null 2>&1 || { echo "Docker isn't running. Start Docker Desktop and try again." >&2; exit 1; }

compose() { docker compose -f docker/docker-compose.dev.yml "$@"; }
sql() { compose exec -T db psql -qX -v ON_ERROR_STOP=1 -U gym -d "$1"; } # reads the SQL from stdin
app() { dotnet run --no-build --project src/Plate.Web -- "$@"; }

compose up -d --wait db
if [ "$reset" = true ]; then
    echo "DROP DATABASE IF EXISTS $database WITH (FORCE);" | sql postgres
fi

# After a merge from main the diploma's own migrations are made again under new names. A database with the old ones can't
# be brought up to date.
query() { compose exec -T db psql -qAtX -U gym -d "$1" -c "$2" < /dev/null; }
if [ -n "$(query postgres "SELECT 1 FROM pg_database WHERE datname = '$database'")" ]; then
    for migration in $(query "$database" 'SELECT "MigrationId" FROM "__EFMigrationsHistory"'); do
        if [ ! -f "src/Plate.Web/Data/Migrations/$migration.cs" ]; then
            echo "The local database is from an older version of this branch ($migration). Run: bash tools/demo/run.sh --reset" >&2
            exit 1
        fi
    done
fi

dotnet build src/Plate.Web --nologo -v quiet
# The first command on a new database also creates it, with the shared exercises and foods.
accounts=$(app role list)
add_account() {
    if ! grep -qF "$1" <<< "$accounts"; then
        printf '%s\n' "$password" | app create-user --email "$1" --name "$2" > /dev/null
    fi
}
add_account demo@plate.local "Александър"
add_account student2@plate.local "Георги"
add_account trainer@plate.local "Мария"
if ! grep -qF "trainer@plate.local  Trainer" <<< "$accounts"; then
    app role grant trainer --email trainer@plate.local
fi
add_account admin@plate.local "Елена"
if ! grep -qF "admin@plate.local  Dev" <<< "$accounts"; then
    app role grant dev --email admin@plate.local
fi
sql "$database" < tools/demo/seed.sql
if [ "$prepare" = true ]; then
    exit 0
fi

cat <<EOT

Plate is starting on http://localhost:5130. Ctrl+C stops it.
  demo@plate.local       four weeks of workouts, weight and food
  student2@plate.local   an empty account
  trainer@plate.local    a trainer with eight programs; demo follows one of them
  admin@plate.local      administrator
  Ten more people, among them ivan@plate.local, another trainer, are in tools/demo/seed.sql.
  Password for all of them: $password

EOT
# Restart by itself after a change that can't be applied to the running app, instead of asking.
export DOTNET_WATCH_RESTART_ON_RUDE_EDIT=1
exec dotnet watch --project src/Plate.Web
