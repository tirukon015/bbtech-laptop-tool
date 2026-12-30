#!/usr/bin/env bash
# Goes back to another installed version. Usage: sudo deploy/rollback.sh [version folder]   Without a name it lists them. Settings stay as they are.
set -euo pipefail
app=/srv/apps/bbtech-diag; now=$(basename "$(readlink "$app/current")")
if [ $# -eq 0 ]; then for r in "$app"/releases/*/; do n=$(basename "$r"); [ "$n" = "$now" ] && echo "$n  (active)" || echo "$n"; done; exit 0; fi
[[ "$1" =~ ^bbtech-diag-[0-9A-Za-z.-]+$ ]] && [ -f "$app/releases/$1/server.js" ] || { echo "Not installed: $1"; exit 1; }
switch() { ln -sfn "$app/releases/$1" "$app/current.new"; mv -T "$app/current.new" "$app/current"; systemctl restart bbtech-diag; }
answers() { for _ in $(seq 20); do sleep 0.5; curl -sf http://127.0.0.1:3120/api/health && { echo; return 0; }; done; return 1; }
switch "$1"; if answers; then echo "Running: $1"; else echo "$1 does not answer. Back to $now."; switch "$now"; answers; exit 1; fi
