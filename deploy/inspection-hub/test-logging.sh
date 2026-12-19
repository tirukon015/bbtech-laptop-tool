#!/usr/bin/env bash
# Runs the real site file in a private nginx (own ports, own folder, no root) and proves that no token reaches its logs.
# Usage: bash test-logging.sh [site.conf]      Changes nothing on the machine.
set -euo pipefail
conf="${1:-$(dirname "$0")/inspection.neksdev.tech.conf}"
nginx="$(command -v nginx || echo /usr/sbin/nginx)"
dir="$(mktemp -d)"; # Two ports that are free right now, asked of the system (a guessed number is sometimes taken).
read -r port up < <(python3 -c "import socket; a=socket.socket(); a.bind(('127.0.0.1',0)); b=socket.socket(); b.bind(('127.0.0.1',0)); print(a.getsockname()[1], b.getsockname()[1])")
cleanup() { [ -f "$dir/nginx.pid" ] && kill "$(cat "$dir/nginx.pid")" 2>/dev/null; [ -n "${stub:-}" ] && kill "$stub" 2>/dev/null; rm -rf "$dir"; return 0; }
trap cleanup EXIT

# The same file, with only the port, the Hub's address and the log folder replaced. The main log stays in the default
# format, as on the server, so a request that fell back to it would be caught.
sed -e "s/listen \[::\]:80;//" -e "s/listen 80;/listen 127.0.0.1:$port;/" -e "s/127\.0\.0\.1:5080/127.0.0.1:$up/" -e "s#/var/log/nginx/#$dir/#" "$conf" > "$dir/site.conf"
cat > "$dir/nginx.conf" <<CONF
pid $dir/nginx.pid;
error_log $dir/error.log;
events { }
http {
  access_log $dir/access.log;
  client_body_temp_path $dir/b; proxy_temp_path $dir/p; fastcgi_temp_path $dir/f; uwsgi_temp_path $dir/u; scgi_temp_path $dir/s;
  include $dir/site.conf;
}
CONF
"$nginx" -e "$dir/error.log" -p "$dir" -c "$dir/nginx.conf" -t 2>"$dir/t" || { cat "$dir/t"; exit 1; }
"$nginx" -e "$dir/error.log" -p "$dir" -c "$dir/nginx.conf"

secret="SECRET$RANDOM$RANDOM"; base="http://127.0.0.1:$port"
get() { curl -s -o /dev/null -w '%{http_code}\n' -H "Host: inspection.neksdev.tech" -H "CF-Connecting-IP: 203.0.113.9" "$@"; }
round() {
  get "$base/dashboard/auth/google/callback?code=$secret&state=$secret"
  get "$base/dashboard/login?done=password"
  get -H "Referer: https://inspection.neksdev.tech/x?token=$secret" "$base/dashboard/reset"
  get -X POST --data "link=$secret&password=$secret" "$base/dashboard/reset/open"
  get -H "Authorization: Bearer $secret" -H "Cookie: bbtech_link=$secret" "$base/api/v1/hardware/devices"
}
down="$(round | sort -u)"                                   # the Hub is down: nginx writes errors
python3 -c "
import http.server,sys
class H(http.server.BaseHTTPRequestHandler):
    def do_GET(s): s.rfile.read(int(s.headers.get('Content-Length') or 0)); s.send_response(200); s.send_header('Content-Length','0'); s.end_headers()
    do_POST=do_GET
    def log_message(s,*a): pass
http.server.ThreadingHTTPServer(('127.0.0.1',$up),H).serve_forever()" & stub=$!
for _ in $(seq 50); do curl -s -o /dev/null "http://127.0.0.1:$up/" && break; sleep 0.1; done
up_codes="$(round | sort -u)"; sleep 0.3

fail=0; check() { if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; fail=1; fi; }
log="$dir/inspection-hub.access.log"
check "errors are answered 502 while the Hub is down, 200 after" '[ "$down" = 502 ] && [ "$up_codes" = 200 ]'
check "no token, code, password, key or cookie in any log" '! grep -rqF "$secret" "$dir" --include="*.log"'
check "nothing of the Hub in the shared access log" '[ ! -s "$dir/access.log" ]'
check "requests are still logged with address, path and status" 'grep -qF "203.0.113.9" "$log" && grep -qE "\"GET /dashboard/auth/google/callback HTTP/1.1\" 502" "$log" && [ "$(wc -l < "$log")" = 10 ]'
check "proxy errors are still logged" 'grep -q "connect() failed" "$dir/inspection-hub.error.log"'
exit $fail
