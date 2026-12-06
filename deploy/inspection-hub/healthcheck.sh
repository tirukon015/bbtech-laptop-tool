#!/usr/bin/env bash
# Health check for the bbtech Inspection Hub. Exit 0 = healthy. Read-only; prints no secrets.
# The foreign-Host check expects the Production configuration (AllowedHosts); a Development run answers 200 there.
#
#   ./healthcheck.sh                      # local service (as systemd/Nginx sees it)
#   ./healthcheck.sh https://inspection.neksdev.tech   # from outside, after the public route exists
set -uo pipefail
BASE="${1:-http://127.0.0.1:5080}"
HOST_HEADER=()
case "$BASE" in http://127.0.0.1*|http://localhost*) HOST_HEADER=(-H "Host: inspection.neksdev.tech");; esac
fail=0
check() { if [ "$2" = "$3" ]; then echo "OK    $1"; else echo "FAIL  $1 (expected $3, got $2)"; fail=1; fi; }

body="$(curl -s --max-time 10 "${HOST_HEADER[@]}" "$BASE/health")"
case "$body" in *'"status":"ok"'*'bbtech Inspection Hub'*) echo "OK    /health names the bbtech Inspection Hub";; *) echo "FAIL  /health: ${body:-no answer}"; fail=1;; esac
check "dashboard sign-in page" "$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 "${HOST_HEADER[@]}" "$BASE/dashboard/login")" 200
check "dashboard requires sign-in" "$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 "${HOST_HEADER[@]}" "$BASE/dashboard")" 302
check "USB API refuses a missing key" "$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 "${HOST_HEADER[@]}" -X POST -H 'Content-Type: application/json' -d '{}' "$BASE/v2/usb/heartbeat")" 401
code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 -H 'Host: not-this-site.example' "$BASE/health")"
case "$code" in 400|403) echo "OK    foreign Host header refused ($code; 403 = refused by Cloudflare)";; *) echo "FAIL  foreign Host header refused (got $code)"; fail=1;; esac
case "$BASE" in https://*)
  code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 "http://${BASE#https://}/health")"
  case "$code" in 301|308) echo "OK    HTTP redirects to HTTPS ($code)";; *) echo "FAIL  HTTP redirects to HTTPS (got $code)"; fail=1;; esac ;;
esac
exit $fail
