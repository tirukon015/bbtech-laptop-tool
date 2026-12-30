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
systemctl daemon-reload; since=$(date '+%Y-%m-%d %H:%M:%S')
off() { systemctl disable --now --quiet bbtech-diag-tunnel; echo "Disconnected again. $1"; exit 1; }
timeout 45 systemctl restart bbtech-diag-tunnel || { journalctl -u bbtech-diag-tunnel --since "$since" -n 10 --no-pager; off "The tunnel did not start."; }
# Cloudflare sends the tunnel's addresses. A tunnel that serves anything else is not DIAG's: this server would get those sites' visitors.
for _ in $(seq 10); do sleep 1; log=$(journalctl -u bbtech-diag-tunnel --since "$since" -o cat --no-pager | grep 'Updated to new configuration' | tail -1 || true); [ -n "$log" ] && break; done
hosts=$(grep -oE 'hostname\\*":\\*"[^"\\]+' <<<"$log" | sed -E 's/.*"//' | sort -u || true)
other=$(grep -vx 'diag.bbtech.com.my' <<<"$hosts" | grep . || true)
[ -z "$other" ] || off "This tunnel already serves: $(tr '\n' ' ' <<<"$other"). Make a new tunnel for DIAG."
systemctl enable --quiet bbtech-diag-tunnel; echo "Connected to tunnel $id."
[ -n "$hosts" ] && echo "Address: https://diag.bbtech.com.my" || echo "Now add the public hostname diag.bbtech.com.my with the service http://127.0.0.1:3120 in Cloudflare."
