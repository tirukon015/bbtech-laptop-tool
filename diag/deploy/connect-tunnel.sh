#!/usr/bin/env bash
# Connects this server to DIAG's Cloudflare Tunnel. Usage: sudo deploy/connect-tunnel.sh   (asks for the token; it is not shown)
set -euo pipefail
want=8c2a4e27-6fbc-4add-9587-9e9756977bf0
[ "$(id -u)" = 0 ] || { echo "Run with sudo."; exit 1; }
read -rsp "Paste the tunnel token (or the whole install command), then Enter: " in; echo
token=$(grep -oE 'eyJ[A-Za-z0-9+/=_-]+' <<<"$in" | tail -1 || true)
[ -n "$token" ] || { echo "No token found in that text."; exit 1; }
id=$(printf '%s' "$token" | python3 -Ic 'import sys,json,base64; s=sys.stdin.read(); print(json.loads(base64.b64decode(s+"="*(-len(s)%4))).get("t",""))' 2>/dev/null || true)
[ "$id" = "$want" ] || { echo "This token is for another tunnel (${id:-unreadable}). Nothing was changed."; exit 1; }
(umask 077; printf '%s' "$token" > /etc/bbtech-diag/tunnel-token)
install -m 644 "$(dirname "$(readlink -f "$0")")/bbtech-diag-tunnel.service" /etc/systemd/system/
systemctl daemon-reload; systemctl enable --quiet bbtech-diag-tunnel
if timeout 45 systemctl restart bbtech-diag-tunnel; then echo "Connected to tunnel $id."; else journalctl -u bbtech-diag-tunnel -n 10 --no-pager; exit 1; fi
