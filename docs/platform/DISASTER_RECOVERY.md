# Disaster recovery: bbtech Inspection Hub

Applies to version 2.1.1. Commands run on the Hub server as an administrator account with `sudo`. Never use these
procedures on an ITMS database: `backup.sh` and `restore.sh` refuse database names containing "itms".

## What is backed up

| Item | Where | How |
|---|---|---|
| Hub database (`bbtech_inspection_hub`) | `/srv/data/bbtech-inspection-hub/backups/hub-<UTC>.dump` | nightly 02:30, `pg_dump --format=custom`, 14 kept |
| Release store (uploaded desktop versions) | `…/backups/releases-<UTC>.tar.gz` | same run |
| Checksums | `…/backups/hub-<UTC>.sha256` | SHA-256 of both files |
| Data Protection keys (decrypt Wi-Fi passwords) | `/srv/data/bbtech-inspection-hub/keys` | **not in the nightly backup**: copy it to the offline backup location after installation and whenever it changes |
| Configuration secrets | `/etc/bbtech-inspection-hub/hub.env`, service account `.pgpass` | **not backed up by the Hub**: kept by the server owner in their password manager |
| USB records | on each USB until a verified backup | the Hub is the backup |

Off-host copies: `deploy/inspection-hub/offsite-pull.sh` runs on a **different** machine with SSH access to the Hub
server and pulls the newest backup set, verifies every SHA-256, optionally encrypts to a GPG public key
(`GPG_RECIPIENT`), keeps 30 sets and exits non-zero on failure (log: `DEST/offsite.log`, status: `DEST/LAST_RESULT`).

```bash
HUB_SSH=<user>@<hub-server> DEST=/path/to/offsite GPG_RECIPIENT=backup@example ./offsite-pull.sh
```

Verified 2026-12-06: a copy pulled to a separate PC restored into a scratch database there with all 43 tables
identical to live. Not yet scheduled; the permanent destination and the encryption key are the owner's choice
(KNOWN_ISSUES K25). Never point it at ITMS backup storage.

## Check that backups are running

Hub → **System health** → "Last server backup" (red when older than 36 hours), or on the server:

```bash
sudo ls -lt /srv/data/bbtech-inspection-hub/backups | head
sudo tail -3 /srv/data/bbtech-inspection-hub/backups/backup.log
```

`backup.log` must be owned by `bbtech-inspection-hub`; if root owns it, cron cannot append to it and the nightly job
silently does nothing (this happened until 2026-12-06).

## Verify a backup restores (do this monthly and after every upgrade)

```bash
T=$(mktemp -d /tmp/hubrestore.XXXX); B=/srv/data/bbtech-inspection-hub/backups
L=$(sudo ls -1t $B | grep '^hub-.*\.dump$' | head -1)
sudo cp $B/$L $B/${L%.dump}.sha256 $T/ && sudo chown -R postgres:postgres $T
sudo -u postgres env PGHOST=/var/run/postgresql /srv/apps/bbtech-inspection-hub/current/deploy/restore.sh $T/$L bbtech_hub_restore_test
# compare row counts of every table with the live database (see docs/platform/TEST_RESULTS.md for the query), then:
sudo -u postgres dropdb bbtech_hub_restore_test; sudo rm -rf $T
```

## Scenario A: the Hub application is broken after an upgrade

Roll back to the previous release (kept under `/srv/apps/bbtech-inspection-hub/releases/`):

```bash
cd /srv/apps/bbtech-inspection-hub
sudo ln -sfn releases/<previous-version> current.new && sudo mv -T current.new current
sudo systemctl restart bbtech-inspection-hub.service
curl -fsS http://127.0.0.1:5080/health
```

Migrations are additive, so the previous version runs on the upgraded database.

## Scenario B: the database is damaged or wrongly changed

1. Stop the Hub: `sudo systemctl stop bbtech-inspection-hub.service` (USBs keep working offline and keep their records).
2. Take a backup of the damaged state first (evidence): `sudo -u bbtech-inspection-hub env PGUSER=bbtech_inspection_hub PGDATABASE=bbtech_inspection_hub /srv/apps/bbtech-inspection-hub/current/deploy/backup.sh`.
3. Restore the chosen backup over the live database:
   `sudo -u postgres env PGHOST=/var/run/postgresql ALLOW_OVERWRITE=yes /srv/apps/bbtech-inspection-hub/current/deploy/restore.sh <dump> bbtech_inspection_hub`
   (refused while the Hub runs).
4. Start the Hub and check System health.
5. Inspections made after the backup are still on the USBs (local copies are removed only after a verified
   backup); they upload again at the next sync. Administrative changes made after the backup must be redone.

## Scenario C: the server is lost

1. New Ubuntu host with PostgreSQL; follow [INSPECTION_HUB_DEPLOYMENT.md](INSPECTION_HUB_DEPLOYMENT.md) to install
   the same Hub version.
2. Restore `hub.env` and `.pgpass` from the owner's password manager, the `keys` directory from its offline copy.
3. Restore the newest off-host database backup with `restore.sh`, and extract the releases archive to
   `/srv/data/bbtech-inspection-hub/`.
4. Point the Cloudflare Tunnel at the new host (owner).
5. USBs reconnect by themselves; their credentials are in the restored database.

Without the `keys` directory, Wi-Fi passwords must be re-entered in the Hub (KNOWN_ISSUES K20).

## Scenario D: a USB is lost or formatted

Hub → USB devices → the USB → **Lost** (blocks its credential immediately on the server), or **Re-issue** for a
formatted stick (same registration id, new generation and enrollment code). On the re-activated stick, USB & Sync →
Recovery downloads the records the Hub holds for it. Records that were never backed up from a lost stick are lost;
the Hub's *Needs attention* list shows USBs with records waiting for backup.
