#!/usr/bin/env bash
# Connects this server to DIAG's Cloudflare Tunnel. Usage: sudo deploy/connect-tunnel.sh   (asks for the token; it is not shown)
# First add the public hostname diag.bbtech.com.my in that tunnel. The connection is kept only when it is the tunnel's one and only address.
# It never changes anything in Cloudflare (it only connects), nor nginx or the shared "cloudflared" service of the other sites.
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
off() { systemctl disable --now --quiet bbtech-diag-tunnel; rm -f /etc/bbtech-diag/tunnel-token; echo "Disconnected again; the token was removed. $1"; exit 1; }
timeout 45 systemctl restart bbtech-diag-tunnel || { journalctl -u bbtech-diag-tunnel --since "$since" -n 10 --no-pager; off "The tunnel did not start."; }
# Cloudflare sends the tunnel's addresses. No list, or any other address: not kept, because this server would get those sites' visitors.
log=""; for _ in $(seq 10); do sleep 1; log=$(journalctl -u bbtech-diag-tunnel --since "$since" -o cat --no-pager | grep 'Updated to new configuration' | tail -1 || true); [ -n "$log" ] && break; done
[ -n "$log" ] || off "Cloudflare did not send the tunnel's addresses. Add the public hostname diag.bbtech.com.my first, then run this again."
hosts=$(grep -oE 'hostname\\*":\\*"[^"\\]+' <<<"$log" | sed -E 's/.*"//' | sort -u || true)
[ -n "$hosts" ] || off "This tunnel has no address yet. Add the public hostname diag.bbtech.com.my, then run this again."
[ "$hosts" = diag.bbtech.com.my ] || off "This tunnel also serves: $(grep -vx diag.bbtech.com.my <<<"$hosts" | tr '\n' ' '). Make a new tunnel for DIAG."
grep -qE '127\.0\.0\.1:3120|localhost:3120' <<<"$log" || off "In Cloudflare, the service of diag.bbtech.com.my must be http://127.0.0.1:3120."
systemctl enable --quiet bbtech-diag-tunnel; echo "Connected to tunnel $id. Its only address: https://diag.bbtech.com.my"
