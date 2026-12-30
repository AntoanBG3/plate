#!/bin/bash
# Make a standalone Linux amd64 release from tracked files at HEAD. No checkout data or registry login needed.
set -euo pipefail
cd "$(dirname "$0")/.."
dest=${1:?Usage: tools/package-self-host.sh OUTPUT_DIRECTORY}
mkdir -p "$dest"
dest=$(cd "$dest" && pwd)
version=$(git rev-parse --short=7 HEAD)
work=$(mktemp -d)
image="plate-self-host:sha-$version"
cleanup() {
    rm -rf "$work"
}
trap cleanup EXIT
git archive HEAD docker/Dockerfile src LICENSE self-host docs/self-hosting.md docs/credits.md | tar -xf - -C "$work"
docker build --platform linux/amd64 --build-arg APP_VERSION="$version" -t "$image" -f "$work/docker/Dockerfile" "$work"
bash tools/smoke-image.sh "$image" "$version"
mkdir "$work/plate-self-host"
cp "$work"/self-host/{compose.yaml,setup.sh} "$work/LICENSE" "$work"/docs/{self-hosting,credits}.md "$work/plate-self-host/"
docker save "$image" -o "$work/plate-self-host/plate-image.tar"
sed -i "s/plate-self-host:local/$image/" "$work/plate-self-host/compose.yaml"
tar -C "$work" -czf "$dest/plate-linux-amd64.tar.gz" plate-self-host
(cd "$dest" && sha256sum plate-linux-amd64.tar.gz > SHA256SUMS)
