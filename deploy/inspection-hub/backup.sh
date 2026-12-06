#!/usr/bin/env bash
# Backs up the bbtech Inspection Hub: its database (pg_dump custom format) and its release store, with SHA-256.
#
#   sudo -u bbtech-inspection-hub ./backup.sh [backup-dir]        (nightly: see the cron entry below)
#
# Example cron entry (/etc/cron.d/bbtech-inspection-hub-backup), 02:30 Kuala Lumpur time on a host set to that zone:
#   30 2 * * * bbtech-inspection-hub /srv/apps/bbtech-inspection-hub/current/deploy/backup.sh >> /srv/data/bbtech-inspection-hub/backups/backup.log 2>&1
#
# Connection: the standard PG* variables (PGHOST, PGPORT, PGUSER, PGDATABASE; the password from ~/.pgpass,
# never on the command line). Defaults: 127.0.0.1:5432, database bbtech_inspection_hub.
# Read-only for the database. Never touches ITMS databases. Keeps the last KEEP backups (default 14).
set -euo pipefail
umask 077

DEST="${1:-/srv/data/bbtech-inspection-hub/backups}"
KEEP="${KEEP:-14}"
RELEASES="${RELEASES:-/srv/data/bbtech-inspection-hub/releases}"
export PGHOST="${PGHOST:-127.0.0.1}" PGPORT="${PGPORT:-5432}" PGDATABASE="${PGDATABASE:-bbtech_inspection_hub}"

case "$PGDATABASE" in *itms*|*ITMS*) echo "Refusing: $PGDATABASE looks like an ITMS database." >&2; exit 2;; esac

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$DEST"
dump="$DEST/hub-$stamp.dump"

pg_dump --format=custom --no-owner --no-privileges --file="$dump.partial" "$PGDATABASE"
mv "$dump.partial" "$dump"
files=("$(basename "$dump")")

if [ -d "$RELEASES" ]; then
  tar -C "$(dirname "$RELEASES")" -czf "$DEST/releases-$stamp.tar.gz" "$(basename "$RELEASES")"
  files+=("releases-$stamp.tar.gz")
fi

( cd "$DEST" && sha256sum "${files[@]}" > "hub-$stamp.sha256" )
pg_restore --list "$dump" > /dev/null    # the archive is readable
echo "Backup written: $dump ($(du -h "$dump" | cut -f1)); checksums in hub-$stamp.sha256"

# Retention: only this script's own files, oldest first.
ls -1 "$DEST"/hub-*.dump 2>/dev/null | sort | head -n -"$KEEP" | while read -r old; do
  s="$(basename "$old" .dump)"; s="${s#hub-}"
  rm -f "$DEST/hub-$s.dump" "$DEST/hub-$s.sha256" "$DEST/releases-$s.tar.gz"
  echo "Removed old backup $s"
done
