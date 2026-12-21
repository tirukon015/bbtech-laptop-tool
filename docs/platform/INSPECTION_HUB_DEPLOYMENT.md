# bbtech Inspection Hub: deployment plan for inspection.neksdev.tech

**Status: in production since 2026-12-05.** The plan below was written before the first deployment and is kept as
the record of how the server was set up; each later release has its own deployment record further down. Steps marked
**[approval]** needed the owner's explicit approval before they were run.

## Three separate systems

| System | What it is | Address |
|---|---|---|
| BBTECH Laptop Tools | Windows desktop app that inspects laptops from registered USBs | runs from the USB |
| bbtech Inspection Hub | This server: inspection USBs, inspection records, sync, backups, analytics, ITMS delivery status | `https://inspection.neksdev.tech` |
| ITMS | The organisation's laptop inventory and reporting system | `itms.neksdev.tech` (not changed by this plan) |

The Hub does not depend on ITMS for its own work. It only relays finished inspections to ITMS, and that relay is off
until an administrator turns it on.

## What was found on the host (read-only check, 2026-12-05)

| Item | Finding |
|---|---|
| DNS for `inspection.neksdev.tech` | **Does not exist** (NXDOMAIN). The `neksdev.tech` zone is on Cloudflare. |
| Host | `bb-spec`, Ubuntu 26.04.1 LTS |
| Traffic path used by every site | Cloudflare Tunnel (`cloudflared`, active) → Nginx on `127.0.0.1:80` → the application on a loopback port |
| Nginx sites | ITMS (production and staging), their databases, erthone, the BBTech Hub demo, tracker. No site for `inspection.neksdev.tech`. |
| Tunnel ingress | 7 hostnames, none for `inspection.neksdev.tech`; last rule returns 404 |
| Port 5080 | Free |
| PostgreSQL | Active on `127.0.0.1:5432` (system cluster). The Hub needs its own database and role there. |
| .NET runtime | Not installed. The Hub is shipped self-contained, so none is needed. |
| Account `bbtech-inspection-hub` | Does not exist yet |

**Naming note:** `/srv/apps/bbtech-hub-mvp` and `bbtech-hub-mvp.service` are a different product (the commerce
platform demo at `mvp-bbtech.neksdev.tech`, with `bbtech.neksdev.tech` reserved for it). The Inspection Hub must not
reuse its folders, service name, port (3010) or hostnames. All names below start with `bbtech-inspection-hub`.

## Prepared files (`deploy/inspection-hub/`)

| File | Goes to | Purpose |
|---|---|---|
| `publish.sh` | run on a build machine | Self-contained linux-x64 build, tarball and SHA-256 |
| `bbtech-inspection-hub.service` | `/etc/systemd/system/` | Runs as its own account on `127.0.0.1:5080`, hardened |
| `hub.env.example` | `/etc/bbtech-inspection-hub/hub.env` (0600 root) | Connection string, public address, ITMS staging relay key |
| `inspection.neksdev.tech.conf` | `/etc/nginx/sites-available/` | Nginx → `127.0.0.1:5080`, real client address from Cloudflare |
| `cloudflared-ingress.snippet.yml` | added to `/etc/cloudflared/config.yml` | Tunnel ingress rule and the DNS route command |
| `backup.sh` | release `deploy/` folder; nightly cron | `pg_dump` + release store, SHA-256, keeps 14 |
| `restore.sh` | release `deploy/` folder | Checksum-verified restore into an empty database |
| `healthcheck.sh` | release `deploy/` folder | Health, sign-in page, key required, Host filter, HTTPS redirect |

## Configuration: one setting for the address

| Where | Setting |
|---|---|
| Server | `Hub:PublicBaseUrl` (`appsettings.Production.json`: `https://inspection.neksdev.tech`; Development: `http://localhost:5080`). Override with the environment variable `Hub__PublicBaseUrl` for staging. A public address that is not HTTPS stops the server at startup. |
| Server host filter | `AllowedHosts` in Production is `inspection.neksdev.tech;localhost;127.0.0.1`; any other Host header gets 400. |
| Desktop app | `SettingsStore.InspectionHubSuggestedUrl` is the only place the address appears. It is offered in Settings when a USB has no address; it is used only after an administrator saves it or enrolls the USB. `BBTECH_API_URL` overrides an empty setting for development and staging. |

## HTTPS

TLS ends at Cloudflare; the tunnel carries the traffic to the host, so no certificate is needed on the host for this
hostname (the same as the other tunnel sites). Requirements that must hold:

* The Cloudflare zone SSL mode and "Always Use HTTPS" make `http://inspection.neksdev.tech` redirect to HTTPS (check
  in the Cloudflare dashboard; not changed by this plan).
* The dashboard cookie is `Secure` when the request arrived over HTTPS. Nginx sends `X-Forwarded-Proto: https`; the Hub
  trusts forwarded headers only from the local machine.
* The desktop app refuses a server address that does not start with `https://`.

## Steps

1. Build: `deploy/inspection-hub/publish.sh` → tarball + SHA-256. *(No approval needed; local.)*
2. **[approval]** Create the account and folders:
   `useradd --system --home /srv/data/bbtech-inspection-hub --shell /usr/sbin/nologin bbtech-inspection-hub`,
   `/srv/apps/bbtech-inspection-hub/releases/<version>`, symlink `current`, `/srv/data/bbtech-inspection-hub`.
3. **[approval]** Database: `CREATE ROLE bbtech_inspection_hub LOGIN PASSWORD …; CREATE DATABASE bbtech_inspection_hub OWNER bbtech_inspection_hub;`
   The password is created on the server and written only into `hub.env`. The Hub creates its tables itself on start
   (migrations 001 to 010 at the time; 027 as of 2.10.0). No ITMS database or role is touched.
4. **[approval]** Install `hub.env` (0600 root) and the systemd unit; `systemctl enable --now bbtech-inspection-hub`;
   check `curl -s http://127.0.0.1:5080/health -H 'Host: inspection.neksdev.tech'`.
5. **[approval]** Create the first administrator and dashboard password with the CLI commands in `docs/SERVER.md`
   (password typed on the server, read from standard input).
6. **[approval, Nginx]** Install the site, `nginx -t`, `systemctl reload nginx`.
7. **[approval, Cloudflare and DNS]** Add the ingress rule, `cloudflared tunnel route dns … inspection.neksdev.tech`,
   restart `cloudflared`.
8. Verify from outside: `/health`, the sign-in page, HTTPS redirect, a wrong Host header is refused.
9. Backups: install the cron entry from `backup.sh` (nightly to `/srv/data/bbtech-inspection-hub/backups`, 14 kept);
   run `deploy/restore.sh <dump> bbtech_inspection_hub_restore` once and drop that database afterwards.
10. Health: `deploy/healthcheck.sh` on the host, then `deploy/healthcheck.sh https://inspection.neksdev.tech` from outside.

## Rollback

* Before step 7: stop and disable the service; nothing public changed.
* After step 7: remove the ingress rule and restart `cloudflared` (the hostname then answers 404), remove the Nginx
  site and reload. The database is kept until the owner decides otherwise; nothing in ITMS is affected at any step.
* A new release: point `current` back at the previous release folder and restart. Migrations only add; a release
  never removes a column a previous release needs.

## Local verification done

The server was run on the development PC with `ASPNETCORE_ENVIRONMENT=Production` against a scratch database and
probed as Nginx would forward requests: `/health` answered `{"status":"ok","service":"bbtech Inspection Hub"}`, the
sign-in page carried the branding and security headers, a request with a foreign Host header got 400, and an
unknown dashboard page got the branded 404. The scratch database was dropped afterwards. **Not tested:** the tunnel,
Nginx and Cloudflare path (nothing installed), and the self-contained Linux build on the host.

## Deployment record (2026-12-05, approved by the owner)

Deployed release `v1.6.0-27-g6b6b730` (commit `6b6b730`, tarball SHA-256 `9a2d0e38…638281b9`, checked on the host).

| Step | Done |
|---|---|
| Host re-checked before deploying | Port 5080 free, account absent, DNS absent, cloudflared/Nginx/PostgreSQL active |
| Account `bbtech-inspection-hub` (system, no shell) | Created |
| `/srv/apps/bbtech-inspection-hub/releases/<version>` (root-owned, read-only to the service), `current` symlink | Created |
| `/srv/data/bbtech-inspection-hub` (service-owned: releases, backups, `.pgpass`) | Created |
| Database `bbtech_inspection_hub`, role `bbtech_inspection_hub` (PostgreSQL 18, 127.0.0.1:5432), PUBLIC access revoked | Created; password generated on the host, only in `hub.env` and the service's `.pgpass` |
| `/etc/bbtech-inspection-hub/hub.env` (0600 root) | Connection string, public address, release store. **No ITMS values: the relay is not configured.** |
| systemd `bbtech-inspection-hub.service` | Enabled and running on 127.0.0.1:5080; 10 migrations applied |
| First administrator `hubadmin` (Super Admin) | Password generated on the host, in `/root/bbtech-inspection-hub-admin.txt` (0600 root). Change it after first sign-in, then delete the file. |
| Nginx site `inspection.neksdev.tech.conf` | Installed, `nginx -t` passed, reloaded |
| Cloudflare tunnel `bbtech-tunnel` (eb16ca8b): ingress rule above the final 404 | Added; backup `/etc/cloudflared/config.yml.bak_20261205_222718`; `ingress validate` OK; cloudflared restarted (all tunnelled sites reconnected within seconds) |
| DNS | `cloudflared tunnel route dns` added the proxied CNAME `inspection.neksdev.tech` |
| Nightly backup | `/etc/cron.d/bbtech-inspection-hub-backup`, 02:30 Asia/Kuala_Lumpur; first backup taken; restore test into a scratch database passed and the scratch database was dropped |

**Verified from outside:** `/health` names the bbtech Inspection Hub; sign-in page 200; dashboard requires sign-in;
USB API refuses a missing key; foreign Host refused (403 at Cloudflare); HTTP → HTTPS 301; real administrator sign-in
302 to `/dashboard` with a `Secure; HttpOnly; SameSite=Strict` cookie. ITMS production and staging, mvp-bbtech and
erthone answered as before.

**Rollback:** remove the `inspection.neksdev.tech` rule from `/etc/cloudflared/config.yml` (or restore the backup above)
and restart cloudflared; delete the DNS record in Cloudflare; remove the Nginx site and reload;
`systemctl disable --now bbtech-inspection-hub`. The database stays until the owner decides.

## Update to v1.8.0 (2026-12-05)

Package `bbtech-inspection-hub-v1.8.0-linux-x64.tar.gz`, SHA-256 `f59f083b…b8aecde9…60338` (full value in the release's
`SHA256SUMS.txt`), checked on the host after upload.

| Step | Result |
|---|---|
| State before | 0 USBs, 0 inspections: no existing stick needed a computer approval for the changeover |
| Backup | `hub-20261205T154936Z.dump` + checksums, run as the service account like the nightly job |
| Release | `/srv/apps/bbtech-inspection-hub/releases/v1.8.0` (root-owned); previous release kept |
| First switch | Failed: the package built on Windows carries no executable bit, systemd refused `BBTech.Api`; the guard switched `current` back to `v1.6.0-27-g6b6b730` within seconds |
| Second switch | `chmod 755 BBTech.Api`, `current` → `v1.8.0`, restart, health OK; migration 011 applied (installations, PIN reset codes, department workflows, Delivery inactive, activation settings) |
| Outside checks | `/health` 200, sign-in 200, Activations/Departments require sign-in, `/v2/directory` without a key 401, HTTP → HTTPS 301. Nginx, tunnel, DNS and ITMS untouched |

**When deploying a package built on Windows, run `chmod 755 BBTech.Api` in the release directory before switching.**
Rollback: `ln -sfn …/releases/v1.6.0-27-g6b6b730 current.new && mv -T current.new current && systemctl restart
bbtech-inspection-hub` (migration 011 is additive; the older release ignores the new columns and tables).

## v2.0.0 update (2026-12-06)

1. Verified backup first, as the service account: `hub-20261205T164736Z.dump` (108 KB) with its SHA-256 file.
2. New persistent key directory for Wi-Fi password encryption: `/srv/data/bbtech-inspection-hub/keys` (owner
   `bbtech-inspection-hub`, mode 700, inside the unit's `ReadWritePaths`). `Hub__KeyDirectory` was appended to
   `/etc/bbtech-inspection-hub/hub.env` (root:root 600). The previous file is kept as `hub.env.bak-v1.8.0` (same permissions).
3. Package `bbtech-inspection-hub-v2.0.0-linux-x64.tar.gz` (SHA-256 `f0990ca5…f475cd`) checked, extracted to
   `releases/v2.0.0`, `chmod 755 BBTech.Api`, switched with the health guard: healthy at the first switch.
4. Migration 012 verified: `wifi_networks` exists, `inspections.work_category` and `operator_employee_ref` exist, no
   user without `employee_number`, `activation.require_computer_approval = false`; the key ring was created.
5. External checks: `/health` 200, sign-in page 200, new pages redirect to sign-in, `/v2/wifi-networks` and
   `/v2/usb/admin-authorization` refuse without a USB key (401), HTTP → HTTPS 301. Nginx, tunnel, DNS and ITMS untouched.
6. Rollback: `releases/v1.8.0` is kept; switch `current` back and restart (migration 012 only adds columns and a table,
   so v1.8.0 runs on the migrated database).

## v2.1.0 update (2026-12-06)

Backup `hub-20261205T172909Z.dump` (112 KB, with SHA-256) taken first, as the service account. Package
`bbtech-inspection-hub-v2.1.0-linux-x64.tar.gz` (SHA-256 `ee116941…c18340`) checked, extracted to `releases/v2.1.0`,
switched with the health guard: healthy at the first switch. No migrations. External checks: `/health` 200, sign-in 200,
`/dashboard/health` and Overview require sign-in, `/v2/wifi-networks` 401 without a key, an unknown Host header 403,
HTTP → HTTPS 301. Rollback: switch `current` to `releases/v2.0.0` and restart. ITMS, nginx, tunnel and DNS untouched.

## v2.1.1 update (2026-12-06)

1. Pre-deploy backup `hub-20261205T185859Z.dump` (checksummed). The nightly backup had never run (root-owned
   `backup.log`); ownership fixed before this update and verified with cron's own command line (KNOWN_ISSUES K28).
2. Backup restoration verified the same night: newest dump restored into scratch `bbtech_hub_restore_test`, all 43
   tables row-identical to live, scratch dropped.
3. `bbtech-inspection-hub-v2.1.1-linux-x64.tar.gz` (SHA-256 `84d31dee…85cc6a`) checked, extracted to
   `releases/v2.1.1`, switched with the health guard: healthy after 2 s.
4. Migration `013_inspection_codes.sql` applied (additive: four columns, one index; 13 migrations in total).
5. Checks: `/health` 200, `/dashboard` 302, USB APIs without a key 401 (`/v1` and `/v2`), wrong Host 400,
   HTTP → HTTPS 301, **HSTS now sent**, no errors in the service journal.
6. Rollback: switch `current` to `releases/v2.1.0` and restart (migration 013 is additive, 2.1.0 runs on it).
7. Untouched: ITMS, nginx (the restricted site config in the repo is **not** applied; K24), Cloudflare Tunnel, DNS.

## nginx: Hub reachable only through the Cloudflare Tunnel (2026-12-06, authorized by the owner)

Before: the Hub's site (`listen 80`) answered direct requests on the LAN and Tailscale (HTTP 200) and set
`X-Forwarded-Proto: https` / `X-Forwarded-For` itself, bypassing Cloudflare. cloudflared reaches nginx at
`http://127.0.0.1:80` for every hostname on this host.

Change (Hub `server` block only): `allow 127.0.0.1; allow ::1; deny all;` in `location /`. `listen 127.0.0.1:80`
was rejected because nginx would then stop serving the other `listen 80` sites to the tunnel on 127.0.0.1.

1. Full backup of `/etc/nginx` to `/root/nginx-backup-20261206T031443`.
2. Diff against the live file: only the header comment and the three access lines.
3. `nginx -t` successful; `systemctl reload nginx`.
4. Verified: Hub through Cloudflare 200 (`/health`, `/dashboard/login`), HTTP → HTTPS 301, through the tunnel path
   (127.0.0.1) 200; direct over Tailscale (the server's Tailscale address) **403**, over the LAN (the server's LAN address) **403**.
   hoststg-itms, itms, erthone, mvp-erthone, mvp-bbtech: same status codes before and after (307/307/200/200/200),
   publicly and directly. nginx and cloudflared active. DNS, Cloudflare Tunnel and Tailscale unchanged.

Rollback: `sudo cp -a /root/nginx-backup-20261206T031443/sites-available/inspection.neksdev.tech.conf /etc/nginx/sites-available/ && sudo nginx -t && sudo systemctl reload nginx`.

## v2.3.0 update (2026-12-13)

1. Before: `releases/v2.2.0` (commit 42132e9), healthy. Migrations 015 and 016 were first run on a restored copy of the nightly backup:
   row counts and roles unchanged, and 2.2.0 starts on the migrated database.
2. Backup as the service account: `hub-20261213T122659Z.dump` and `releases-20261213T122659Z.tar.gz`, checksums verified. Settings copied to
   `/etc/bbtech-inspection-hub/hub.env.bak-v2.2.0` (same permissions); `hub.env` itself was not changed.
3. `bbtech-inspection-hub-v2.3.0-linux-x64.tar.gz` (SHA-256 `da2785c5…18e631`, commit 6b74baf) extracted to `releases/v2.3.0`, switched with the
   health guard: healthy after 2 s.
4. 16 migrations. Accounts, roles and password hashes identical before and after; every existing table kept its row count.
5. Outside checks: `/health` and sign-in 200; every Hub page and CSV export without a session goes to sign-in; hardware API and USB routes
   without a key or with a wrong key 401; HTTP to HTTPS 301; HSTS and content policy present; no warning in the service journal. The pages behind
   the sign-in were checked on a local copy of the data, not on the live site.
6. Google sign-in and email: not configured ([AUTHENTICATION-SETUP.md](../AUTHENTICATION-SETUP.md)).
7. The desktop app 2.3.0 is **not** published to USBs yet. After a trial on a real laptop, as the service account with the Hub's environment:
   `BBTech.Api publish-release <BBTech-Laptop-Tool-2.3.0.exe> 2.3.0 stable "notes"`.
8. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.2.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   The database stays as it is.
9. Untouched: ITMS, nginx, Cloudflare Tunnel, DNS and the other sites (same answers afterwards).

## v2.3.1 update (2026-12-13)

1. Before: `releases/v2.3.0` (commit 6b74baf), healthy. Migration 017 was first run on a restored copy of the production backup: existing row
   counts unchanged, and 2.3.0 starts on the migrated database. The copy was deleted.
2. Backup as the service account: `hub-20261213T135710Z.dump` and `releases-20261213T135710Z.tar.gz`, checksums verified. Settings copied to
   `hub.env.bak-v2.3.0`; `hub.env` itself was not changed.
3. `bbtech-inspection-hub-v2.3.1-linux-x64.tar.gz` (SHA-256 `486c6e9e…c581fd`, commit 8ca593e) extracted to `releases/v2.3.1`, switched with the
   health guard: healthy after 2 s. 17 migrations. Accounts, roles, password hashes and existing row counts identical.
4. nginx: full backup in `/root/nginx-backup-20261213T215729`, then only the Hub's site file replaced, `nginx -t`, reload. The six sites behind
   the tunnel gave the same answers before and after. Direct access over LAN and Tailscale still 403.
5. Token check on the live site: seven requests with a made-up token (reset, invitation, confirmation, Google callback, sign-in, hardware API,
   form) and the same token in the referrer. Found in **no** file under `/var/log/nginx`, nor in the Hub, cloudflared or system log. Requests are
   still logged with address, path and status in `inspection-hub.access.log`, rotated daily with the other nginx logs.
6. Google sign-in and email: still not configured. The pages behind the sign-in were checked on a local copy, not on the live site.
7. The desktop app 2.3.1 is **not** published to USBs. After a trial on a real laptop ([HARDWARE-VALIDATION.md](../HARDWARE-VALIDATION.md)), as the service
   account with the Hub's environment: `BBTech.Api publish-release <BBTech-Laptop-Tool-2.3.1.exe> 2.3.1 stable "notes"`.
8. Rollback of the Hub: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.3.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`. The database stays.
   Rollback of nginx: `sudo cp -a /root/nginx-backup-20261213T215729/sites-available/inspection.neksdev.tech.conf /etc/nginx/sites-available/ && sudo nginx -t &&
   sudo systemctl reload nginx`. Email links of 2.3.0 carry the token in the address again after a Hub rollback; keep the new nginx file.

## v2.4.3 update (2026-12-19, asked for by the owner)

1. Before: `releases/v2.3.1`, healthy, 17 migrations, 6 USBs (all active), 4 inspections. ITMS: relay off, no `Itms__*` values.
2. Rehearsal on a copy of the production database in a separate container: migrations 018 to 020 applied; every row of all 56 tables
   unchanged (checksums over the original columns); 2.3.1 still starts on the migrated copy. 32 pages opened signed in on the copy.
3. Backup as the service account: `hub-20261219T051228Z.dump` and `releases-20261219T051228Z.tar.gz`, checksums verified. Settings copied to
   `hub.env.bak-v2.3.1`; `hub.env` itself was not changed.
4. `bbtech-inspection-hub-v2.4.3-linux-x64.tar.gz` (SHA-256 `ff0101ab...4f5f7eae`, commit 27fc174, tag v2.4.3) extracted to `releases/v2.4.3`,
   switched with the health guard: healthy after 1 s. 20 migrations.
5. After: the same checksums on the live database. Only `platform_settings` (two new defaults), `schema_migrations` and sign-in sessions differ.
   The new ITMS profile is disabled without address or key; no USB holds the ITMS permission.
6. Outside: `/health` 200, sign-in page 200, `/dashboard` 302, `/v2/directory` and `/v2/itms/credential` 401 without a key, HTTP to HTTPS 301.
   ITMS, mvp-bbtech and erthone answered as before. nginx, tunnel and DNS untouched.
7. Not done: the signed-in pages were not opened on the live site (no account was created for the check); the desktop program was not
   published to the update channel.
8. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.3.1 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   Migrations 018 to 020 only add; 2.3.1 runs on them.

## v2.5.0 update (2026-12-19, asked for by the owner)

1. Before: `releases/v2.4.3`, healthy, 20 migrations.
2. Rehearsal on a fresh copy of the production database in a separate container: migration 021 applied; every row of all 62 tables unchanged
   (checksums over the original columns); 2.4.3 still starts on the migrated copy. 33 pages opened signed in on the copy.
3. Backup as the service account: `hub-20261219T054441Z.dump` and `releases-20261219T054441Z.tar.gz`, checksums verified. `hub.env` not changed.
4. `bbtech-inspection-hub-v2.5.0-linux-x64.tar.gz` (SHA-256 `410fb2eb...9a815d52`, commit bb31171, tag v2.5.0) extracted to `releases/v2.5.0`,
   switched with the health guard: healthy after 1 s. 21 migrations.
5. After: the same checksums on the live database; only `platform_settings` (`itms.path` = DIRECT) and `schema_migrations` differ. The ITMS profile is
   the default, disabled, without address or credential. No USB holds the ITMS permission. The relay is off.
6. Outside: `/health` 200, sign-in page 200, `/dashboard` and `/dashboard/api` 302 to sign-in, every `/v2` route 401 without a key, the admin API 401,
   HTTP to HTTPS 301. ITMS, mvp-bbtech and erthone answered as before. nginx, tunnel and DNS untouched.
7. Not done: the signed-in pages were not opened on the live site; the desktop program was not published to the update channel.
8. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.4.3 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   Migration 021 only adds; 2.4.3 runs on it (checked).

## v2.6.0 update (2026-12-19, asked for by the owner)

1. Before: `releases/v2.5.0`, healthy, 21 migrations. 2.6.0 changes the interface only and has no migration.
2. Rehearsal: every page opened signed in on a copy of the production database at four widths (all 200, no script errors).
3. Backup as the service account: `hub-20261219T063102Z.dump` and `releases-20261219T063102Z.tar.gz`, checksums verified. `hub.env` not changed.
4. `bbtech-inspection-hub-v2.6.0-linux-x64.tar.gz` (SHA-256 `939d7ca5...b52a072c`, commit 2281f68, tag v2.6.0) extracted to `releases/v2.6.0`,
   switched with the health guard: healthy after 1 s.
5. After: the same row counts and the same checksum over all inspections as before.
6. Outside: `/health` 200, sign-in page 200 with the new stylesheet, the font served as `font/woff2`, `/dashboard` 302 to sign-in, every `/v2` route 401
   without a key. ITMS, mvp-bbtech and erthone answered as before.
7. Not done: the signed-in pages were not opened on the live site after this update.
8. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.5.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`. No database step.

## v2.7.0 update (2026-12-19, asked for by the owner)

1. Before: `releases/v2.6.0`, healthy, 21 migrations.
2. Rehearsal on a fresh copy of the production database: migration 022 applied; inspections and USB rows identical before and after; 2.6.0 still
   starts on the migrated copy; every page opened signed in in Chromium, Firefox and WebKit.
3. Backup as the service account: `hub-20261219T070928Z.dump` and `releases-20261219T070928Z.tar.gz`, checksums verified. `hub.env` not changed.
4. `bbtech-inspection-hub-v2.7.0-linux-x64.tar.gz` (SHA-256 `87a76153...b5f95464`, commit 60169b4, tag v2.7.0) extracted to `releases/v2.7.0`,
   switched with the health guard: healthy after 1 s. The running program reports `2.7.0+60169b4fb23f...`.
5. After: 22 migrations (`022_usb_groups.sql`), the same row counts and the same checksums over inspections and USBs as before. No group exists.
6. Outside: `/health` 200, sign-in page 200, `/dashboard` and `/dashboard/usb-groups` 302 to sign-in, every `/v2` route 401 without a key.
   ITMS, mvp-bbtech and erthone answered as before.
7. Not done: the signed-in pages were not opened on the live site after this update.
8. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.6.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   No database step: 2.6.0 ignores the new table and column.

## 2.8.0 (2026-12-19)

1. Before: `releases/v2.7.0`, healthy, 22 migrations.
2. Migrations 023 (release signatures), 024 (laptop status table) and 025 (two-step sign-in) first run on a fresh copy of
   production: inspections, USBs, users, audit rows and every laptop status identical; 2.7.0 starts and answers on the
   migrated copy.
3. Backup `hub-20261219T084029Z.dump`, checksums verified. Package `bbtech-inspection-hub-v2.8.0-linux-x64.tar.gz`
   (SHA-256 `a0b5bce87448c4007aa8c3e093788939b36d570766a83708b6140096da88e29b`), built from tag `v2.8.0`.
4. Extracted to `releases/v2.8.0` (root-owned, `chmod 755 BBTech.Api`), switched with the health guard: healthy after 1 s.
   25 migrations; laptop status drift 0; inspections, USBs and users identical to before.
5. Outside: `/health` and sign-in 200; `/dashboard`, `/dashboard/connect` and `/dashboard/login/code` redirect to sign-in;
   `/v2/directory` and `/v2/itms/credential` 401 without a key; HTTP to HTTPS 301; HSTS and Server-Timing present.
6. The temporary `release-check` account was retired (`BBTech.Api retire-account`): sign-in removed, sessions ended,
   marked inactive, history kept. Remaining Super Admin able to sign in: `hubadmin`.
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.7.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   The database stays (the migrations are additive).

## 2.9.0 (2026-12-19)

1. Before: `releases/v2.8.0`, healthy, 25 migrations; last upload four days earlier (quiet moment).
2. Migration 026 first run on a fresh copy of production: every table identical apart from the two new empty tables,
   two new settings and the migration record; the four PENDING relay rows unchanged and unbound. 2.8.0 starts and
   answers on the migrated copy. The undo script `deploy/inspection-hub/rollback/026_integration_platform.down.sql`
   returned the copy to checksums identical with production before 026, and 2.9.0 migrated it again.
3. Backup `hub-20261219T095544Z.dump`, checksums verified, 66 tables. Package
   `bbtech-inspection-hub-v2.9.0-linux-x64.tar.gz` (SHA-256 `45629080188f04392182649a668b9d7946234377f61a39d8264b7e4a84600755`),
   built from tag `v2.9.0`.
4. Extracted to `releases/v2.9.0` (root-owned, `chmod 755 BBTech.Api`), switched with the health guard: healthy after 2 s.
   26 migrations; laptop status drift 0; every table identical to the copy taken before the upgrade (compared in UTC)
   apart from the expected additions. No integration attempt, no report; the ITMS connection unchanged (switched off,
   no key); direct sending still the path; relay off.
5. Outside: `/health` and sign-in 200; `/dashboard`, `/dashboard/connect` and the queues redirect to sign-in;
   `/v2/config` 401 without a key; HTTP to HTTPS 301; HSTS and Server-Timing present; the other sites answer as before.
6. No real integration was enabled. docs/INTEGRATIONS.md section 8 lists what is needed from ITMS and from the employee
   performance system's owner.
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.8.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   The database stays (026 is additive; 2.8.0 was checked on it).

## 2.10.0 (2026-12-19)

1. Before: `releases/v2.9.0`, healthy, 26 migrations; one USB sending heartbeats every 15 minutes, no upload in
   progress (quiet moment).
2. Migration 027 first run on a fresh copy of production (8 USBs): applied in under 0.3 s; changing a USB id or number
   is refused, other updates work; 2.9.0 started on the migrated copy and every main page answered 200. On 2.10.0,
   BBT-USB-0007 shows "Authorised" and "Connection not configured" with the fix.
3. Backup `hub-20261219T114906Z.dump` with the release store, checksums verified, 68 tables. (`backup.sh` as the service user
   asked for a database password; the same files were made with `pg_dump` as postgres.) Package
   `bbtech-inspection-hub-v2.10.0-linux-x64.tar.gz` (SHA-256 `18143009b3ceca1ebe2025f73bb03e05c47200951b80a381893a37ad4dfdf31a`),
   built from tag `v2.10.0`.
4. Extracted to `releases/v2.10.0` (root-owned, `chmod 755 BBTech.Api`), switched with the health guard: healthy after
   1 s. 27 migrations, trigger present, 8 USBs. ITMS connection unchanged (switched off, never tested, no attempts);
   direct sending still the path; relay off.
5. Outside: `/health` and sign-in 200; `/dashboard`, the USB list and labels redirect to sign-in; `/v2/config` 401
   without a key; HTTP to HTTPS 301; HSTS, CSP and Server-Timing present; the other sites answer as before.
   Signed-in pages on the live Hub not opened (needs the owner's sign-in).
6. GitHub release v2.10.0 carries the Windows program as an **unsigned preview** (built and started by Windows CI on
   the merge commit). The Hub's update channels were not changed: stable stays 2.2.0 until a signed build exists.
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.9.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   The database stays (027 adds only a trigger; 2.9.0 was checked on it).

## 2.12.0 (2026-12-21)

1. Before: `releases/v2.10.0`, healthy, 27 migrations (2.11.0 was never deployed, so this update applies `028` and
   `029`). 11 USBs, 5 of them allowed to send to ITMS; one connection `itms` (test, switched off, no address, no key).
2. Rehearsal on a fresh copy of production: per-table checksums differ only in the three `migration_029_*` tables
   (new), `schema_migrations` (27 → 29), `usb_devices` (the 5 sending USBs now name `itms` as their own connection) and
   `usb_events` (+5, actor `migration 029`). The undo script
   `deploy/inspection-hub/rollback/029_usb_itms_destination.down.sql` returned `usb_devices` to its checksum from before.
   The 2.10.0 release files start on the migrated copy and its main pages answer.
3. Backup `hub-20261221T055216Z.dump`, checksums verified, 68 tables. Package
   `bbtech-inspection-hub-v2.12.0-linux-x64.tar.gz` (SHA-256 `bff3fd319d4bcbd024efdd6a5d856fc7648546b7166cf1d465dbf8bcadfb8e7d`),
   built from tag `v2.12.0`.
4. Extracted to `releases/v2.12.0` (root-owned, `chmod 755 BBTech.Api`), switched with the health guard: healthy after 1 s.
   29 migrations. USBs 0007 to 0011 assigned to `itms`, 0001 to 0006 to none; `itms.path` DIRECT, relay off; the `itms`
   connection unchanged (switched off, no key). No warning or error in the service log. A USB synced after the switch.
5. Outside: `deploy/healthcheck.sh https://inspection.neksdev.tech` all OK; `/dashboard/connect` and `/dashboard/usbs`
   redirect to sign-in; `/v2/itms/credential` 401 without or with a wrong USB key.
6. Not done on production: signing in. The pages were walked through in a browser on the migrated copy only, against
   stand-in ITMS servers. No real ITMS address or key has been entered; that is the owner's step
   (docs/API-CONNECTIONS.md).
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.10.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   2.10.0 runs on the migrated database. To also restore the previous USB settings, run the undo script from step 2.

## 2.12.1 (2026-12-21)

1. Before: `releases/v2.12.0`, healthy, 29 migrations, 12 USBs (6 with an ITMS website). No migration in this update.
2. Change: the list of ITMS websites (activating a USB, and a USB's page) has one more choice, "No permission (not
   approved for ITMS submission)"; USB Management shows ITMS submission Enabled or Disabled.
3. Backup `hub-20261221T092722Z.dump`, checksums verified. Rehearsal on a copy of it with the new package, in a
   browser, with two accounts made in the copy only: a Super Admin activated a USB with no permission (ACTIVE, no ITMS
   website, a one-time code); the USB enrolled and synced, was told `NOT_PERMITTED`, and `/v2/itms/credential`
   answered 403; an Admin got 403 for giving a permission, taking one away and activating; giving and taking the
   permission as Super Admin reached the USB at its next heartbeat. The 12 existing USBs kept the same checksum
   (id, status, ITMS website, permission).
4. Package `bbtech-inspection-hub-v2.12.0-9-gd3132a3-linux-x64.tar.gz` (SHA-256
   `bb95bf8e020d3eab5ea2aaa63534201e531c8cf59bb49ee972a36976a58f0b25`, commit d3132a3, no tag) extracted to
   `releases/v2.12.1`, switched with the health guard: healthy after 1 s, no warning in the log, the USB checksum
   unchanged, `deploy/healthcheck.sh https://inspection.neksdev.tech` all OK.
5. Downloads: nginx location `/downloads/` (alias `/var/www/bbtech-downloads/`, root-owned, GET and HEAD only, no
   listing) added to the site; the previous file is `inspection.neksdev.tech.conf.bak-20261221` beside it. Laptop
   Tool 2.12.1 (not code-signed) is in `laptop-tool/2.12.1/`; downloaded back over HTTPS with matching SHA-256; PUT,
   POST, DELETE and the folder listing answer 403.
6. Not done on production: signing in. Not tested by anyone yet with 2.12.1: a real USB, a sending to a real ITMS.
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.12.0 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   2.12.0 runs on the same database; a USB activated with no permission is shown there with ITMS website "None".

## 2.12.2 (2026-12-21)

1. Before: `releases/v2.12.1`, healthy, 29 migrations, 12 USBs, 3 submissions (all received by the Host STG ITMS).
   One ITMS connection is enabled: `test-server-host-stg`. No production ITMS connection exists on the Hub.
2. Change: Dashboard card **Workflow** and column **Stage in ITMS**; the Hub asks each enabled ITMS connection for
   the stage of the requests it confirmed (see `docs/API-CONNECTIONS.md`). Migration `030` (additive).
3. Backup `hub-20261221T105132Z.dump`, checksums verified. Rehearsal on a copy of it with the new package and the
   stage check switched off: migration 030 applied, USBs and inspections unchanged, Dashboard, ITMS submissions and
   Laptop status opened signed in (an account made in the copy only) at 1366 and 390 px: all 200, no script error,
   no sideways scrolling.
4. Package `bbtech-inspection-hub-v2.12.0-11-gaa2399c-linux-x64.tar.gz` (SHA-256
   `60e431f3cfd9beeb42c118b8b6f108c7730b60b6883b2250e278fa675331e445`, commit aa2399c) extracted to
   `releases/v2.12.2`, switched with the health guard: healthy after 1 s, no warning or error in the log.
5. After: 30 migrations. Submissions (the columns that existed before), USBs and inspections have the same checksums
   as in the backup. 40 s after the start the three submissions carried `PENDING_INITIAL_QC`, answered by the Host
   STG ITMS; its Inspection Queue holds the same three laptops as not yet reviewed.
   `deploy/healthcheck.sh https://inspection.neksdev.tech` all OK.
6. Not done on production: signing in (the Workflow card was seen only in the rehearsal copy).
7. Rollback: `sudo ln -sfn /srv/apps/bbtech-inspection-hub/releases/v2.12.1 /srv/apps/bbtech-inspection-hub/current.new && sudo mv -T
   /srv/apps/bbtech-inspection-hub/current.new /srv/apps/bbtech-inspection-hub/current && sudo systemctl restart bbtech-inspection-hub`.
   2.12.1 runs on the migrated database (it does not read the new columns).

## 2.15.0 (prepared 2026-12-22, not deployed yet: notes for the deployment)

1. Change: beside **Stage in ITMS** the Hub shows **Final Testing in ITMS**, **Shipment in ITMS** and **ITMS last
   answered**, read from four optional fields of the stage answer it already asks for (`final_testing_status`,
   `final_tested_at`, `shipment_status`, `shipped_at`). The Hub does not receive or pass on the Final Testing and
   shipment update: the Laptop Tool sends it straight to ITMS. ITMS stage `DELIVERED` is now shown as **Sold**
   (the stored word is unchanged).
2. Migration `031_itms_final_testing_shipment.sql` (additive): five nullable columns on `itms_submissions`
   (`itms_final_testing_status`, `itms_final_tested_at`, `itms_shipment_status`, `itms_shipped_at`,
   `itms_reported_at`) and one fill of `itms_reported_at` from the last successful stage check. It runs by itself
   when the Hub starts. Expect 31 migrations afterwards; submissions, USBs and inspections must be unchanged.
3. An ITMS website that does not send the new fields yet keeps working: stage as before, Final Testing and shipment
   shown as "Not reported by ITMS".
4. Rollback: switch `current` back to the previous release and restart, as for 2.12.2. The previous release runs on
   the migrated database (it does not read the new columns). To remove the columns as well:
   `deploy/inspection-hub/rollback/031_itms_final_testing_shipment.down.sql`.

### 2.15.0, second part: Hub management (prepared 2026-12-22, not deployed)

5. Change: USB Management can edit a registration, act on many USBs at once and refuses a second registration of
   the same USB; **Laptop Lifecycle** shows the counts ITMS reports for the seven stages and the laptops behind
   each; **Submissions** has search, a page per submission with its history, and Retry; **ITMS API Connections**
   shows last success and last error. Described in `docs/API-CONNECTIONS.md`. The sidebar keeps its design; its
   entries are now Overview, Laptop Inspections, Laptop Lifecycle, Employees & Performance, USB Management,
   Submissions, ITMS API Connections, Workflow & QC, Reports, Activity History, System Settings.
6. Migrations, all additive, run by themselves when the Hub starts. Expect 34 afterwards.
   - `032_usb_duplicate_protection.sql`: five columns on `usb_devices` (`hardware_fingerprint`, `name_exempt`,
     `fingerprint_exempt`, `duplicate_of`, `duplicate_note`), two functions, two partial unique indexes
     (`ux_usb_devices_name`, `ux_usb_devices_fingerprint`) and the table `usb_bulk_runs`. USBs that already share
     a name or a hardware serial number are **not** changed, merged or deleted: the oldest keeps the name, each
     later one is marked "Possible duplicate" (exempt from the index, with a `DUPLICATE_FLAGGED` line in its
     history) and keeps working until a Super Admin settles it.
   - `033_itms_lifecycle.sql`: the table `itms_lifecycle` (last answer per connection).
   - `034_itms_submission_history.sql`: the table `itms_submission_events` with one "Earlier state" line per
     existing submission, three nullable columns on `itms_submissions` (`retry_requested_at`,
     `retry_requested_by`, `retry_result`) and an index on the serial number.
7. Check after the migration: row counts of every existing table are unchanged, except `usb_events` (one line more
   per USB marked as a possible duplicate) and `schema_migrations` (34). `SELECT registration_id, duplicate_of,
   duplicate_note FROM usb_devices WHERE name_exempt OR fingerprint_exempt` lists the USBs to look at.
8. No new setting. The lifecycle counts are asked by the same worker as the stages (`Itms:StatusWorker`), every 6
   minutes. The ITMS website must have `POST /api/devices/lifecycle`; one that does not is shown as "does not
   report lifecycle counts yet".
9. Rollback: switch `current` back and restart. The previous release runs on the migrated database, with one
   thing to know: it does not maintain `hardware_fingerprint`, and it can be refused by the unique name index when
   somebody registers a name that is in use (it then shows an error instead of the existing registration). To
   remove the additions: `deploy/inspection-hub/rollback/034_...`, `033_...`, `032_...down.sql`, in that order.
   They leave USBs, history and the audit log as they are; the history of submissions and of bulk runs is dropped
   with their tables.
10. Rehearsal done on 2026-12-22 on a throwaway PostgreSQL 18 with the Hub's own migrations 001 to 031 and
    test-only seed data (12 USBs with two duplicate pairs, 240 submissions): 032 to 034 applied, row counts
    compared per table, the three rollbacks run, and the migrations applied again. The backup of the live Hub
    could not be read by the account that did the work, so the rehearsal did **not** use real data: repeat the
    row count check on a restored copy of the live backup before deploying.

### 2.15.0, third part: laptop history and traceability (prepared 2026-12-22, not deployed)

11. Change: the Hub stores every attempt of every test (sent by Laptop Tool 2.15 and copied from the sealed
    inspections it already holds), shows the full history of a laptop on one page, shows what each employee
    recorded, and can show what ITMS knows about a laptop beside its own records. Described in
    `docs/platform/TRACEABILITY.md`. The sidebar keeps its design; its entries are now the owner's nine:
    Overview, Laptop Traceability, Laptop Lifecycle, Employee Activity, USB Management, Submissions, ITMS API
    Connections, Activity History, System Settings. The pages that were entries of their own are tabs now:
    Inspection history, Laptop status, Laptops in period, Hardware history and Returns under Laptop Traceability;
    QC approvals, E-commerce Final QC and Change approvals under Laptop Lifecycle; Performance, Employees,
    Departments, Reports and Testing analytics under Employee Activity; General Testing under System Settings.
    Every address is unchanged.
12. Migrations, both additive, run by themselves when the Hub starts. Expect 36 afterwards.
    - `035_test_attempts.sql`: tables `test_attempts`, `test_attempt_deletions`, `test_attempt_conflicts`,
      `traceability_backfill_runs`, `traceability_backfill_items`, two functions with their triggers, and three
      indexes on existing tables (`ix_laptops_serial_upper`, `ix_inspections_system_uuid`,
      `ix_inspections_board_serial`).
    - `036_itms_traceability.sql`: tables `itms_laptop_links`, `itms_history_snapshots` with seven child tables,
      `correction_events`, `traceability_sync_log`, `hub_references_sent`, and five columns on `integrations`
      for the scheduled refresh (off by default).
13. Check after the migration: the row count of every existing table is unchanged except `schema_migrations`
    (36). The new tables are empty.
14. After the deployment, a Super Admin opens **Laptop Traceability > Backfill** and presses the button. It copies
    the test results of the sealed inspections into the new table in steps; press again while it says paused.
    It can be run again at any time and does not count anything twice. Until it has run, laptops inspected before
    2.15 show a note instead of their tests.
15. No new setting. The scheduled refresh of laptop history from ITMS is off for every connection and uses the
    same worker as the stage checks (`Itms:StatusWorker`) when a Super Admin switches it on. An ITMS website
    needs `POST /api/devices/traceability` and `/api/devices/traceability/references`; one without them is shown
    as "This ITMS does not provide this yet".
16. Rollback: switch `current` back and restart. The previous release runs on the migrated database. Laptop Tools
    on 2.15 then get 404 for their test records, keep them and send them later. To remove the additions:
    `deploy/inspection-hub/rollback/036_itms_traceability.down.sql`, then `035_test_attempts.down.sql`. They
    leave every earlier table as it is. Test records received from Laptop Tools are dropped with their table and
    the USBs will not send them again: dump `test_attempts`, `test_attempt_deletions` and
    `test_attempt_conflicts` first.
17. Rehearsal done on 2026-12-22 on a throwaway PostgreSQL 18 with test-only data put in through the Hub's own
    addresses (3 laptops, 3 sealed inspections, 141 test records, 1 USB): the two rollbacks run on the migrated
    copy (17 tables, 5 columns and 2 functions removed, every other table's row count unchanged), then 035 and
    036 applied again by the Hub's own migration command (row counts unchanged, second run "up to date"). The
    rehearsal did **not** use real data: repeat the row count check on a restored copy of the live backup before
    deploying.
