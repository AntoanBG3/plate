#!/usr/bin/env bash
# Collects what is handed in on the flash drive (ukazania/predavane.md) in diploma/dist/predavane: the note, the slides,
# the source code, a dump of the database with the demo data, and a README with the accounts.
#
# Build the documents first, as described in diploma/README.md. The source code is the last commit, so files that aren't
# in git (bin, obj, personal details) can't get into it.
#
# Usage: bash diploma/predavane/package.sh
set -euo pipefail
cd "$(dirname "$0")/../.."

[ -z "$(git status --porcelain)" ] || { echo "There are uncommitted changes. The package has only what is committed, so commit first." >&2; exit 1; }

dist=diploma/dist
out=$dist/predavane
shopt -s nullglob
slides=("$dist"/*_Presentation.pptx)
[ "${#slides[@]}" -eq 1 ] || { echo "Expected one *_Presentation.pptx in $dist, found ${#slides[@]}." >&2; exit 1; }
name=$(basename "${slides[0]}" _Presentation.pptx)
documents=("$dist/$name.docx" "$dist/$name.pdf" "$dist/${name}_Presentation.pptx" "$dist/${name}_Presentation.pdf")
for file in "${documents[@]}"; do
    [ -f "$file" ] || { echo "$file is missing." >&2; exit 1; }
    # A document older than its text or pictures would be handed in out of date.
    sources=(diploma/zapiska diploma/diagrams diploma/screenshots)
    [[ $file == *_Presentation.* ]] && sources=(diploma/prezentatsiya diploma/screenshots)
    changed=$(find "${sources[@]}" -name node_modules -prune -o -type f ! -name '*.sh' ! -name README.md -newer "$file" -print -quit)
    [ -z "$changed" ] || { echo "$changed has changed since $file was made. Build it again." >&2; exit 1; }
done

rm -rf "$out"
mkdir -p "$out"/{1_Zapiska,2_Prezentatsiya,3_Izhoden_kod,4_Baza_danni}
cp "${documents[@]:0:2}" "$out/1_Zapiska/"
cp "${documents[@]:2}" "$out/2_Prezentatsiya/"
sed 's/$/\r/' diploma/predavane/README.txt > "$out/README.txt" # line endings for Notepad
git archive HEAD | tar -x -C "$out/3_Izhoden_kod"

# The dump comes from a database of its own, so the one used for rehearsing the demo stays as it is.
compose() { docker compose -f docker/docker-compose.dev.yml "$@"; }
database=plate_handin
was_running=$(compose ps -q --status running db)
cleanup() {
    echo "DROP DATABASE IF EXISTS $database WITH (FORCE);" | compose exec -T db psql -qX -U gym -d postgres
    [ -n "$was_running" ] || compose stop db
}
trap cleanup EXIT
PLATE_DEMO_DATABASE=$database bash tools/demo/run.sh --reset --prepare
compose exec -T db pg_dump -U gym --no-owner --no-privileges "$database" < /dev/null > "$out/4_Baza_danni/plate_demo.sql"

echo
du -sh "$out"/*
if ! grep -q '"toolsStatement": *"[^"]' diploma/zapiska/title-page.local.json; then
    echo "Not ready to hand in: the introduction still has the reminder about the statement on the tools used (toolsStatement in title-page.local.json)." >&2
fi
echo "The package is in $PWD/$out"
