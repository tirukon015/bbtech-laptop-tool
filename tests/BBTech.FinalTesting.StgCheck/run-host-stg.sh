#!/usr/bin/env bash
# Runs the Final Testing client check (Program.cs) against an ITMS STAGING website and leaves it as it was.
# Everything that names the server comes from the environment; nothing secret is printed.
#   STG_DB_CONTAINER  docker container of the STAGING database (psql as postgres)
#   STG_ENV_FILE      env file that holds ITMS_LAPTOP_TOOL_API_KEY (or ITMS_API_KEY) of the staging website
#   STG_BASE          address of the staging website, for example http://127.0.0.1:3001
#   STG_TESTER, STG_OPER, STG_NOBODY   e-mail addresses of three staging TEST accounts
#   STG_STATE         a folder for the run's files (removed at the end)
#   STG_IMAGE         docker image with dotnet and mono;  STG_REPO  the repository root (already built)
set -u
for v in STG_DB_CONTAINER STG_ENV_FILE STG_BASE STG_TESTER STG_OPER STG_NOBODY STG_STATE STG_IMAGE STG_REPO; do [ -n "${!v-}" ] || { echo "missing $v"; exit 2; }; done
case "$STG_DB_CONTAINER" in *prod*) echo "refusing: this looks like a production database"; exit 2;; esac
case "$STG_BASE" in *:3002*|*itms.*) echo "refusing: this looks like a production website"; exit 2;; esac
KEY=$(grep -E '^ITMS_LAPTOP_TOOL_API_KEY=' "$STG_ENV_FILE" | head -1 | cut -d= -f2- | tr -d '"'"'"' \r')
[ -n "$KEY" ] || KEY=$(grep -E '^ITMS_API_KEY=' "$STG_ENV_FILE" | head -1 | cut -d= -f2- | tr -d '"'"'"' \r')
[ -n "$KEY" ] || { echo "no key"; exit 1; }
sql() { docker exec -i "$STG_DB_CONTAINER" psql -U postgres -d postgres -At -v ON_ERROR_STOP=1 "$@"; }
TESTER=$STG_TESTER; OPER=$STG_OPER; NOBODY=$STG_NOBODY
# temporary personal codes, made for this run only
TC=$(shuf -i 100000-999999 -n 1); OC=$(shuf -i 100000-999999 -n 1); NC=$(shuf -i 100000-999999 -n 1)
counts() { sql -c "select 'main_device='||(select count(*) from main_device)||' device_request_items='||(select count(*) from device_request_items)||' main_sales='||(select count(*) from main_sales)||' workflow_tool_codes='||(select count(*) from workflow_tool_codes)||' workflow_user_roles='||(select count(*) from workflow_user_roles)||' device_final_checks='||(select count(*) from device_final_checks)||' device_shipments='||(select count(*) from device_shipments)"; }

cleanup() {
  sql -q <<SQL >/dev/null
set itms.environment='staging';
delete from public.main_sales where device_id in (select id from public.main_device where serial_number like 'ZZ-E2E-%');
delete from public.main_device where serial_number like 'ZZ-E2E-%';
delete from public.workflow_tool_codes where user_id in (select id from public.profiles where email in ('$TESTER','$OPER','$NOBODY'));
delete from public.workflow_user_roles where user_id in (select id from public.profiles where email in ('$TESTER','$OPER','$NOBODY'));
delete from public.workflow_settings_events where event like 'tool_code%' and new_value in (select coalesce(nullif(username,''),email) from public.profiles where email in ('$TESTER','$OPER','$NOBODY'));
SQL
  rm -rf "$STG_STATE/final-testing" "$STG_STATE/check-id.txt" "$STG_STATE/record-id.txt"
}
trap cleanup EXIT
cleanup
BEFORE=$(counts); echo "before: $BEFORE"

sql -q <<SQL
insert into public.workflow_user_roles (user_id, role_key) select id, 'final_inspector' from public.profiles where email='$TESTER';
insert into public.workflow_user_roles (user_id, role_key) select id, r from public.profiles, unnest(array['final_qc','shipment']) r where email='$OPER';
insert into public.workflow_tool_codes (user_id, code_hash) select id, extensions.crypt('$TC', extensions.gen_salt('bf',10)) from public.profiles where email='$TESTER';
insert into public.workflow_tool_codes (user_id, code_hash) select id, extensions.crypt('$OC', extensions.gen_salt('bf',10)) from public.profiles where email='$OPER';
insert into public.workflow_tool_codes (user_id, code_hash) select id, extensions.crypt('$NC', extensions.gen_salt('bf',10)) from public.profiles where email='$NOBODY';
insert into public.main_device (serial_number, device_name, status, fc_shp, hw_serial) values ('ZZ-E2E-1', 'ZZ E2E laptop 1', 'Posted', 'FC', 'ZZE2EHW0001');
insert into public.main_device (serial_number, device_name, status, fc_shp) values ('ZZ-E2E-2', 'ZZ E2E laptop 2', 'Posted', 'SHP');
SQL
OID=$(sql -c "select id from profiles where email='$OPER'")
approve() { sql -q -c "begin; select set_config('request.jwt.claim.sub','$OID',true), set_config('request.jwt.claims', json_build_object('sub','$OID','role','authenticated')::text, true); set local role authenticated; select public.device_final_check_decide('$1','approved','ZZ E2E approved',null); commit;" >/dev/null; }

mkdir -p "$STG_STATE"
export ITMS_KEY="$KEY" ITMS_BASE="$STG_BASE" TESTER_LOGIN="$TESTER" TESTER_CODE="$TC" OPER_LOGIN="$OPER" OPER_CODE="$OC"
phase() {
  docker run --rm --network host -e ITMS_KEY -e ITMS_BASE -e TESTER_LOGIN -e TESTER_CODE -e OPER_LOGIN -e OPER_CODE -e STG_STATE=/state \
    -v "$STG_REPO":/src:ro -v "$STG_STATE":/state "$STG_IMAGE" \
    bash -c "mono /src/tests/BBTech.FinalTesting.StgCheck/bin/Release/net472/BBTech.FinalTesting.StgCheck.exe $1; rc=\$?; chown -R $(id -u):$(id -g) /state; exit \$rc"
}
phase before-approval; R1=$?
REQ=$(sql -c "select final_qc_required from public.workflow_settings where id='default'")
C1=$(cat "$STG_STATE/check-id.txt" 2>/dev/null)
if [ -n "$C1" ]; then
  [ "$REQ" = t ] && approve "$C1"
  phase after-approval; R2=$?
else echo "FAIL  no round was made, the second phase was not run"; R2=1; fi
LEFT=$(sql -c "select (select count(*) from device_final_checks c join main_device d on d.id=c.device_id where d.serial_number like 'ZZ-E2E-%')||' rounds, '||(select count(*) from device_shipments s join main_device d on d.id=s.device_id where d.serial_number like 'ZZ-E2E-%')||' shipments'")
echo "made on the test laptops in this run: $LEFT"
cleanup
AFTER=$(counts); echo "after:  $AFTER"
[ "$BEFORE" = "$AFTER" ] && echo "PASS  staging is as it was before" || echo "FAIL  staging counts differ"
ZZ=$(sql -c "select count(*) from main_device where serial_number like 'ZZ-%'"); echo "ZZ laptops left: $ZZ"
[ "$R1" = 0 ] && [ "$R2" = 0 ] && [ "$BEFORE" = "$AFTER" ]
