set -euo pipefail
read -rsp "Paste the BBTECH token (hidden), then Enter: " t; echo
t=$(grep -oE 'eyJ[A-Za-z0-9+/=_-]+' <<<"$t" | tail -1 || true)
id=$(printf %s "$t" | python3 -Ic 'import sys,json,base64; s=sys.stdin.read(); print(json.loads(base64.b64decode(s+"="*(-len(s)%4)))["t"])' 2>/dev/null || true)
[ "$id" = 901498d2-e12c-45aa-ac16-60e6845ed344 ] || { echo "Not the bb-tunnel token. Nothing was saved."; exit 1; }
umask 077; printf %s "$t" > "${1:-/etc/cloudflared-bbtech/token}"; echo "Saved for bb-tunnel."
