#!/usr/bin/env bash
# End-to-end tests in the official Playwright container (Chromium and WebKit). Usage: scripts/e2e.sh [playwright arguments]
set -euo pipefail
cd "$(dirname "$0")/.."
v=$(node -p 'require("@playwright/test/package.json").version')
exec docker run --rm --init --ipc=host -u "$(id -u):$(id -g)" -e HOME=/tmp -e CI=1 -v "$PWD:/w" -w /w "mcr.microsoft.com/playwright:v$v-noble" npx playwright test "$@"
