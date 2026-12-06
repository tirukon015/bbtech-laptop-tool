#!/usr/bin/env bash
# Restores a bbtech Inspection Hub backup made by backup.sh into a database.
#
#   ./restore.sh /srv/data/bbtech-inspection-hub/backups/hub-20261205T010000Z.dump [target-database]
#
# Safety:
#  - the checksum file next to the dump must match;
#  - the target must be EMPTY (restore into a new database, check it, then switch the Hub over), unless
#    ALLOW_OVERWRITE=yes is set, which needs the Hub service stopped first;
#  - names that look like ITMS databases are refused.
# The restored database is then brought up to the current schema by the Hub's own migrations at start.
set -euo pipefail

DUMP="${1:?usage: restore.sh <hub-*.dump> [target-database]}"
TARGET="${2:-${PGDATABASE:-bbtech_inspection_hub_restore}}"
export PGHOST="${PGHOST:-127.0.0.1}" PGPORT="${PGPORT:-5432}"

case "$TARGET" in *itms*|*ITMS*) echo "Refusing: $TARGET looks like an ITMS database." >&2; exit 2;; esac
[[ "$TARGET" =~ ^[a-z][a-z0-9_]{0,62}$ ]] || { echo "Refusing: database name must be lowercase letters, digits and _" >&2; exit 2; }
[ -f "$DUMP" ] || { echo "No such file: $DUMP" >&2; exit 2; }

dir="$(cd "$(dirname "$DUMP")" && pwd)"; name="$(basename "$DUMP")"; stamp="${name#hub-}"; stamp="${stamp%.dump}"
sums="$dir/hub-$stamp.sha256"
[ -f "$sums" ] || { echo "Checksum file missing: $sums" >&2; exit 2; }
( cd "$dir" && grep -E "[ *]$name$" "$sums" | sha256sum --check --status ) || { echo "Checksum mismatch: $name" >&2; exit 3; }
echo "Checksum OK: $name"

exists="$(psql -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$TARGET'")"
if [ "$exists" != "1" ]; then
  createdb "$TARGET"
  echo "Created database $TARGET"
else
  tables="$(psql -d "$TARGET" -tAc "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'")"
  if [ "$tables" != "0" ] && [ "${ALLOW_OVERWRITE:-}" = "yes" ] && systemctl is-active --quiet bbtech-inspection-hub.service 2>/dev/null; then
    echo "Refusing: stop bbtech-inspection-hub.service before overwriting $TARGET." >&2
    exit 4
  fi
  if [ "$tables" != "0" ] && [ "${ALLOW_OVERWRITE:-}" != "yes" ]; then
    echo "Refusing: $TARGET already has $tables tables. Restore into a new database, or stop the Hub and set ALLOW_OVERWRITE=yes." >&2
    exit 4
  fi
fi

pg_restore --no-owner --no-privileges --clean --if-exists --exit-on-error --dbname="$TARGET" "$DUMP"
echo "Restored into $TARGET:"
psql -d "$TARGET" -tAc "SELECT 'inspections: ' || count(*) FROM inspections UNION ALL SELECT 'usb registrations: ' || count(*) FROM usb_devices UNION ALL SELECT 'migrations: ' || count(*) FROM schema_migrations"
