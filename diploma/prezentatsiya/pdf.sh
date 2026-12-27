#!/usr/bin/env bash
# Turns the slides into a PDF, the copy for a computer without PowerPoint. LibreOffice runs in a container, because the
# server has no office suite. Run it after `npm run build`.
#
# Usage: bash diploma/prezentatsiya/pdf.sh
set -euo pipefail
cd "$(dirname "$0")/../dist"

shopt -s nullglob
slides=(*_Presentation.pptx)
[ "${#slides[@]}" -eq 1 ] || { echo "Expected one *_Presentation.pptx in $PWD, found ${#slides[@]}. Run: npm run build" >&2; exit 1; }

# Carlito has the widths of Calibri, the font of the slides.
docker build -q -t plate-slides-pdf - > /dev/null <<'EOT'
FROM debian:trixie-slim
RUN apt-get update && apt-get install -y --no-install-recommends libreoffice-impress fonts-crosextra-carlito && rm -rf /var/lib/apt/lists/*
EOT
docker run --rm --log-driver none -v "$PWD:/work" -w /work -u "$(id -u):$(id -g)" -e HOME=/tmp plate-slides-pdf \
    soffice -env:UserInstallation=file:///tmp/profile --headless --convert-to pdf "${slides[0]}" > /dev/null
echo "$PWD/${slides[0]%.pptx}.pdf"
