#!/usr/bin/env bash
# Off-server copy of the bbtech Inspection Hub backups. Runs on a DIFFERENT machine (not the Hub server) that can
# reach the Hub server over SSH (for example through Tailscale), and pulls the newest nightly backup set:
#
#   HUB_SSH=<user>@<hub-server> DEST=/path/to/offsite/bbtech-hub ./offsite-pull.sh
#
# - Copies hub-<UTC>.dump, releases-<UTC>.tar.gz and hub-<UTC>.sha256 of the newest set (skips a set already copied).
# - Verifies the SHA-256 of every file after the copy; a mismatch deletes the partial copy and fails.
# - With GPG_RECIPIENT set, encrypts the copied files to that PUBLIC key (gpg --encrypt) and removes the plain copies;
#   the decryption key never needs to be on this machine or the server. Without it, files are kept as-is in DEST
#   (protect DEST: owner-only permissions, encrypted disk).
# - Keeps the newest KEEP sets (default 30) in DEST.
# - Writes one line per run to DEST/offsite.log and DEST/LAST_RESULT; exits non-zero on any failure, so the scheduler
#   (cron, systemd timer, Windows Task Scheduler) can alert on it.
# Never touches ITMS data or ITMS backup storage. Read-only on the Hub server.
set -euo pipefail
umask 077

: "${HUB_SSH:?set HUB_SSH, e.g. <user>@<hub-server>}"
: "${DEST:?set DEST, the off-server folder}"
SRC="${SRC:-/srv/data/bbtech-inspection-hub/backups}"
KEEP="${KEEP:-30}"
mkdir -p "$DEST"
log() { echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $*" | tee -a "$DEST/offsite.log"; }
fail() { log "FAILED: $*"; echo "FAILED $(date -u +%Y-%m-%dT%H:%M:%SZ) $*" > "$DEST/LAST_RESULT"; exit 1; }
trap 'fail "unexpected error on line $LINENO"' ERR

latest="$(ssh -o BatchMode=yes "$HUB_SSH" "sudo ls -1 '$SRC'" | grep -E '^hub-[0-9]{8}T[0-9]{6}Z\.sha256$' | sort | tail -1)"
[ -n "$latest" ] || fail "no backup sets found on the server"
stamp="${latest#hub-}"; stamp="${stamp%.sha256}"
set_dir="$DEST/$stamp"
if [ -f "$set_dir/VERIFIED" ]; then log "set $stamp already copied and verified"; echo "OK $(date -u +%Y-%m-%dT%H:%M:%SZ) $stamp (already present)" > "$DEST/LAST_RESULT"; exit 0; fi
rm -rf "$set_dir.partial"; mkdir -p "$set_dir.partial"

files="$(ssh -o BatchMode=yes "$HUB_SSH" "sudo cat '$SRC/$latest'" | awk '{print $2}' | tr -d '*' | tr '\n' ' ')"
ssh -o BatchMode=yes "$HUB_SSH" "sudo tar -C '$SRC' -cf - '$latest' $files" | tar -xf - -C "$set_dir.partial"
( cd "$set_dir.partial" && sed 's/ \*/  /' "$latest" | sha256sum -c --quiet - ) || { rm -rf "$set_dir.partial"; fail "checksum mismatch for set $stamp"; }

if [ -n "${GPG_RECIPIENT:-}" ]; then
  for f in $files; do gpg --batch --yes --trust-model always --recipient "$GPG_RECIPIENT" --output "$set_dir.partial/$f.gpg" --encrypt "$set_dir.partial/$f" && rm -f "$set_dir.partial/$f"; done
  ( cd "$set_dir.partial" && sha256sum ./*.gpg > encrypted.sha256 )
fi
date -u +%Y-%m-%dT%H:%M:%SZ > "$set_dir.partial/VERIFIED"
mv "$set_dir.partial" "$set_dir"
log "copied and verified set $stamp ($(du -sh "$set_dir" | cut -f1))${GPG_RECIPIENT:+, encrypted to $GPG_RECIPIENT}"

ls -1d "$DEST"/2*Z 2>/dev/null | sort | head -n -"$KEEP" | while read -r old; do rm -rf "$old"; log "removed old set $(basename "$old")"; done
echo "OK $(date -u +%Y-%m-%dT%H:%M:%SZ) $stamp" > "$DEST/LAST_RESULT"
