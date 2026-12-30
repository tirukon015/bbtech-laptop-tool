#!/usr/bin/env bash
# Installs or updates BBTECH DIAG on the server. Usage: sudo deploy/install.sh <package.tar.gz>
# Goes back to the previous version by itself when the new one does not answer. Touches nothing but bbtech-diag.
set -euo pipefail
pkg=$(readlink -f "$1"); here=$(cd "$(dirname "$0")" && pwd); app=/srv/apps/bbtech-diag; name=$(basename "$pkg" .tar.gz)
[[ "$name" =~ ^bbtech-diag-[0-9A-Za-z.-]+$ ]] || { echo "Not a DIAG package: $pkg"; exit 1; }
id bbtech-diag >/dev/null 2>&1 || useradd --system --home "$app" --no-create-home --shell /usr/sbin/nologin bbtech-diag
install -d -m 755 "$app" "$app/releases"; install -d -m 700 /etc/bbtech-diag
[ -f /etc/bbtech-diag/diag.env ] || { install -m 600 /dev/null /etc/bbtech-diag/diag.env; printf 'SESSION_SECRET=%s\nDIAG_USERS=[]\n' "$(openssl rand -hex 32)" > /etc/bbtech-diag/diag.env; echo "Created /etc/bbtech-diag/diag.env: add the inspectors and the ITMS connection."; }
[ -d "$app/releases/$name" ] || tar -C "$app/releases" --no-same-owner -xzf "$pkg"
chmod -R u=rwX,go=rX "$app/releases/$name"
install -m 644 "$here/bbtech-diag.service" /etc/systemd/system/bbtech-diag.service; systemctl daemon-reload
old=$(readlink "$app/current" || true); switch() { ln -sfn "$1" "$app/current.new"; mv -T "$app/current.new" "$app/current"; systemctl restart bbtech-diag; }
switch "$app/releases/$name"; systemctl enable --quiet bbtech-diag
for _ in $(seq 20); do sleep 0.5; curl -sf http://127.0.0.1:3120/api/health && { echo; echo "Running: $name"; exit 0; }; done
echo "The new version does not answer."; journalctl -u bbtech-diag -n 15 --no-pager
if [ -n "$old" ]; then switch "$old"; echo "Back on $(basename "$old")"; fi; exit 1
