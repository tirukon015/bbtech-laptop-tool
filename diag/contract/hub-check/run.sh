#!/usr/bin/env bash
# Proves the Hub mode of BBTECH DIAG against the real Hub code: throw-away PostgreSQL, made-up keys, mock ITMS.
# Needs docker, node, the image of generate.sh and a built web application (npm run build).
set -euo pipefail
cd "$(dirname "$0")/../../.."; root=$PWD; work=$(mktemp -d); name=bbtech-diag-hubcheck-$$; pids=()
trap 'kill "${pids[@]}" 2>/dev/null || true; docker rm -f $name-pg $name-hub >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
docker run -d --name $name-pg -e POSTGRES_PASSWORD=test -e POSTGRES_DB=hub -p 127.0.0.1:55439:5432 postgres:18 >/dev/null
git ls-files -z src/BBTech.Core server/BBTech.Api tests/fixtures Directory.Build.props | xargs -0 cp --parents -t "$work"
mkdir -p "$work/diag/contract"; cp -r diag/contract/hub-check "$work/diag/contract/"; echo "bb:x:$(id -u):$(id -g)::/tmp:/bin/sh" > "$work/passwd"
mkdir -p "$HOME/.cache/bbtech-diag-nuget" # packages are kept, so the next run is quick
docker run -d --name $name-hub --network host -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -v "$work/passwd:/etc/passwd:ro" -e NUGET_PACKAGES=/nuget -v "$HOME/.cache/bbtech-diag-nuget:/nuget" -v "$work:/w" -w /w "${BBTECH_SDK_IMAGE:-bbtech-dev-sdk:local}" \
  dotnet run --project diag/contract/hub-check -- "Host=127.0.0.1;Port=55439;Username=postgres;Password=test;Database=hub" http://127.0.0.1:55440 http://127.0.0.1:55441 test-key-not-a-secret >/dev/null
for _ in $(seq 100); do code=$(docker logs $name-hub 2>&1 | sed -n 's/^CODE=//p'); [ -n "$code" ] && break; [ "$(docker inspect -f '{{.State.Running}}' $name-hub)" = true ] || break; sleep 1; done
[ -n "$code" ] || { docker logs $name-hub 2>&1 | tail -30; exit 1; }
cd "$root/diag/web"; node tests/fixtures/mock-itms.mjs 55441 >/dev/null & pids+=($!)
node scripts/hub-enroll.mjs http://127.0.0.1:55440 "$code" > "$work/hub.env" 2> "$work/enroll.log" || { cat "$work/enroll.log"; exit 1; }
if node scripts/hub-enroll.mjs http://127.0.0.1:55440 "$code" >/dev/null 2>&1; then echo "A code worked twice"; exit 1; fi
set -a; . "$work/hub.env"; SESSION_SECRET=$(node -p 'crypto.randomBytes(32).toString("hex")'); DIAG_INSECURE_COOKIE=local-test-only
DIAG_USERS=$(node -e 'const c=crypto,s=c.randomBytes(16);console.log(JSON.stringify([{id:"T",name:"Inspector One",hash:`scrypt$32768$8$1$${s.toString("base64url")}$${c.scryptSync("hub-check-pw",s,32,{N:32768,r:8,p:1,maxmem:1<<27}).toString("base64url")}`}]))'); set +a
node node_modules/next/dist/bin/next start -p 55442 >"$work/web.log" 2>&1 & pids+=($!)
for _ in $(seq 30); do curl -sf http://localhost:55442/api/health >/dev/null && break; sleep 0.5; done
sql() { docker exec $name-pg psql -U postgres -d hub -Atc "$1"; }
export -f sql; export name
HUBCHECK=1 npx vitest run --config vitest.hub.config.ts || { cat "$work/web.log"; docker logs $name-hub 2>&1 | tail -20; exit 1; }
