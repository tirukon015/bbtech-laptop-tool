#!/usr/bin/env bash
# Builds the self-contained server package: diag/web/dist/bbtech-diag-<version>-<commit>.tar.gz
set -euo pipefail
cd "$(dirname "$0")/../web"
npm ci --no-audit --no-fund >/dev/null; npm run build >/dev/null
v="$(node -p 'require("./package.json").version')-$(git rev-parse --short HEAD)"; out=dist/bbtech-diag-$v; mkdir -p "$out"
cp -r .next/standalone/. "$out/"; mkdir -p "$out/.next"; cp -r .next/static "$out/.next/"; cp -r public "$out/"
if find "$out" -name '.env*' -not -path '*/node_modules/*' | grep -q .; then echo "A settings file got into the package. Stopped."; exit 1; fi
tar -C dist -czf "$out.tar.gz" "bbtech-diag-$v"; (cd dist && sha256sum "bbtech-diag-$v.tar.gz")
