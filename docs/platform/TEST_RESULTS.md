# Test results

| Date | Commit | Suite | Result | Kind |
|---|---|---|---|---|
| 2026-12-05 | 2e446ce (baseline) | Client `BBTech.Core.Tests` | 829 passed, 0 failed | Automated |
| 2026-12-05 | 2e446ce (baseline) | Desktop build (Release) | 0 errors, 2 warnings | Build |
| 2026-12-05 | 2e446ce (baseline) | Server `BBTech.Api.Tests` | 29 passed, 0 failed (local PostgreSQL 17) | Automated |
| 2026-12-05 | 6d1b1cc | Client `BBTech.Core.Tests` | 958 passed, 0 failed | Automated |
| 2026-12-05 | phase 3-5 checkpoint | Client `BBTech.Core.Tests` | 970 passed, 0 failed | Automated |
| 2026-12-05 | phase 3-5 checkpoint | Server `BBTech.Api.Tests` | 46 passed, 0 failed (includes USB end-to-end: save, sync, cleanup, format, recover) | Automated, simulated USB folder |
| 2026-12-05 | phase 3-5 checkpoint | Desktop build (Release) | 0 errors | Build |
| 2026-12-05 | c2597b5 | Server `BBTech.Api.Tests` | 73 passed, 0 failed (includes 14 dashboard counting tests, 5 dashboard page tests, 8 relay tests against a simulated ITMS) | Automated, simulated ITMS |
| 2026-12-05 | 04aa310 | Client `BBTech.Core.Tests` | 1047 passed, 0 failed (includes storage accuracy tests from 28ee1cb) | Automated |
| 2026-12-05 | 04aa310 | Server `BBTech.Api.Tests` | 73 passed, 0 failed | Automated |
| 2026-12-05 | 04aa310 | Desktop build (Release) | 0 errors | Build |
| 2026-12-05 | 04aa310 | Storage changes on real hardware (HDD, SSHD, multi-disk, HD Sentinel XML with serials) | Not tested: no device available | Needs H6 |
| 2026-12-05 | 28c4c47 | Client `BBTech.Core.Tests` | 1059 passed, 0 failed (independent modes, six-test default, sealing sessions, ITMS key removal) | Automated |
| 2026-12-05 | 0d726e7 | Server `BBTech.Api.Tests` | 81 passed, 0 failed (enrollment, independent modes, Inspection Hub branding and address checks) | Automated |
| 2026-12-05 | 6d9738d | Client `BBTech.Core.Tests` | 1059 passed, 0 failed | Automated |
| 2026-12-05 | 6d9738d | Desktop build (Release) | 0 errors | Build |
| 2026-12-05 | 6d9738d | Inspection Hub in Production mode on the development PC (scratch database) | Passed: health names the service, branded sign-in and 404, foreign Host refused with 400 | Local, simulated proxy |
| 2026-12-05 | 6d9738d | Tunnel, Nginx and Cloudflare path for `inspection.neksdev.tech` | Not tested: not installed (needs H3) | Blocked |
| 2026-12-05 | 2a7a7db | Server `BBTech.Api.Tests` | 92 passed, 0 failed (remote configuration, releases and updates, USB events, analytics, every Hub page, CSRF) | Automated |
| 2026-12-05 | c5e72ad | Server `BBTech.Api.Tests` | 93 passed, 0 failed, including `PlatformEndToEndTests`: two USBs through enrollment, inspections, offline, sync and receipts, dashboard figures, QR, JSON export, ITMS relay queue, repeat vs duplicate, format, recovery, cleanup, revocation, analytics | Automated, simulated USB folders and ITMS |
| 2026-12-05 | c5e72ad | Client `BBTech.Core.Tests` | 1073 passed, 0 failed | Automated |
| 2026-12-05 | 1f00994 | Desktop build (Release) and start in Dark and Light themes | 0 errors; starts and stays running; log confirms the theme applied | Local |
| 2026-12-05 | bd89e0a | Hub run locally (`run-local.ps1` on `bbtech_localtest`) | Passed: sign-in, register USB, enrollment code (single use), USB enrolled and heartbeat, all 11 Hub pages 200, no key on any page | Local, test-only admin |
| 2026-12-05 | bd89e0a | `backup.sh` / `restore.sh` / `healthcheck.sh` (Git Bash, local PostgreSQL) | Passed: backup with SHA-256; restore into a new database; refused: non-empty target, ITMS name, tampered dump | Local |
| 2026-12-05 | bd89e0a | Physical USB, formatting a real stick, QR scanner, ITMS staging | Not tested | Needs H1, H7 |
| 2026-12-05 | 6b6b730 (deployed) | Production at https://inspection.neksdev.tech | Passed: health, sign-in page, sign-in required, key required, foreign Host refused, HTTP→HTTPS, admin sign-in with Secure cookie; backup + restore test on the host; other tunnelled sites unaffected | Production |
| 2026-12-05 | 46d1ccc | Server `BBTech.Api.Tests` | 101 passed, 0 failed (adds `ActivationAndDirectoryTests`: enrolling computer activated, second computer pending → approved → revoked, missing computer id 428, computer limit, copied stick held until accepted, re-enrollment clears it, PIN reset code once and per USB, directory delivery and disable, attribution columns) | Automated |
| 2026-12-05 | 46d1ccc | Client `BBTech.Core.Tests` | 1088 passed, 0 failed (adds `DepartmentWorkflowAndActivationTests`: department session, Finish attribution and mismatch, old records unchanged, offline policy, minimum version, refusals, computer id, PIN lockout persistence, PIN set authorization, upload states) | Automated |
| 2026-12-05 | 46d1ccc | Desktop build (Release) and start from an empty folder | 0 errors; starts, computer reference read from uuid+board+windows, activation screen (no Hub configured), no errors in the log | Local |
| 2026-12-05 | 46d1ccc | Hub locally on `bbtech_localtest` (migration 011 on existing data) | Passed: Departments, Employees, Activations pages 200; department added; employee with two departments; disable; edit form shows both checkboxes; audit entries | Local, test-only admin |
| 2026-12-05 | 46d1ccc | Desktop screens clicked through by a person; physical sticks | Not tested | K13, H7 |
| 2026-12-05 | v1.8.0 (deployed) | Production update at https://inspection.neksdev.tech | Passed after one automatic rollback (missing executable bit, fixed): health, sign-in, new pages require sign-in, directory API refuses without a key, HTTP→HTTPS; migration 011 applied | Production |
| 2026-12-06 | 2.0.0 (pre-commit) | Client `BBTech.Core.Tests` | 1098 passed, 0 failed (adds `PlatformTwoTests`: General Testing never mismatches, cross-department needs the acknowledgement, permanent employee reference, Hub checklist order/blocking/sealing in mode CHECKLIST, Wi-Fi hash and replacement, portability binding policy; two 1.8 tests updated to the 2.0 rules, not weakened) | Automated |
| 2026-12-06 | 2.0.0 (pre-commit) | Server `BBTech.Api.Tests` on local PostgreSQL 17 | 103 passed, 0 failed (adds `AcceptanceScenarioTests` end to end: department + employee + checklist set up in the Hub, one enrollment code used once, Laptop A sync, offline General + cross-department checklist inspections, upload with receipts, Laptop B with the same USB and no duplicates, idempotent re-upload, new inspection of the same laptop, employee ID edit with history preserved, new task and encrypted Wi-Fi delivered, technician code single-use and purpose-scoped, revocation refused on both laptops, audit entries; and Hub page/navigation/theme/CSRF tests) | Automated |
| 2026-12-06 | 2.0.0 | EXE smoke start | Started in Light and Dark, stopped by PID; log shows the theme applied; activation screen captured from the app window: black background, readable inputs and brand-blue button in Dark | Manual (automated start) |
| 2026-12-06 | v2.0.0 (deployed) | Production update at https://inspection.neksdev.tech | Passed at the first switch: health, sign-in, new pages require sign-in, new USB APIs refuse without a key, HTTP→HTTPS; migration 012 verified; release assets downloaded and checked with `sha256sum -c` | Production |
| 2026-12-06 | 2.1.0 (pre-commit) | Client `BBTech.Core.Tests` | 1098 passed, 0 failed | Automated |
| 2026-12-06 | 2.1.0 (pre-commit) | Server `BBTech.Api.Tests` on local PostgreSQL 17 | 105 passed, 0 failed (adds: refused uploads recorded and shown under Needs attention; 5 wrong technician codes then 429 even for a valid code; System health shows facts without secrets; restoring an earlier checklist version publishes a new version and keeps history) | Automated |
| 2026-12-06 | 2.1.0 | **Real EXE against a local test Hub** (throwaway database, test-only employees/codes), driven by UI Automation on this development computer; screenshots taken from the app's own windows | Activation failed with a thread error (fixed, then passed); start screen with General Testing + Hub departments 4 per row; Packing checklist (mandatory blocks Finish, N/A allowed); *Who performed this inspection?*; exact mismatch text with Go Back / Proceed Anyway; saved, uploaded automatically, Hub row: DEPARTMENTAL / CHECKLIST / Packing / T-101 / performer Hardware / mismatch + override / receipt; returned to start; live switch to Dark; General Testing hardware screen in Dark (duplicate panel found and fixed). The USB was a folder on the fixed disk, not a physical stick. | Manual UI (simulated USB) |
| 2026-12-06 | v2.1.0 (deployed) | Production update at https://inspection.neksdev.tech | Passed at the first switch; release assets downloaded and checked with `sha256sum -c` | Production |

## 2.1.1 (2026-12-06)

| Date | Commit | Suite / check | Result | Kind |
|---|---|---|---|---|
| 2026-12-06 | 2.1.1 | Client `BBTech.Core.Tests` | 1114 passed, 0 failed | Automated |
| 2026-12-06 | 2.1.1 | Server `BBTech.Api.Tests` | 112 passed, 0 failed (local PostgreSQL 17) | Automated |
| 2026-12-06 | 2.1.1 | Activation regression source rule run against the 2.0.0 `StartViews.cs` | fails as expected ("StartViews.cs line 126"); passes on 2.1.1 | Automated (mutation check) |
| 2026-12-06 | 2.1.1 | Dependency scan `dotnet list package --vulnerable --include-transitive` (desktop, Hub) | no vulnerable packages | Automated |
| 2026-12-06 | production | Backup **restoration**: newest production dump restored into scratch `bbtech_hub_restore_test` with `restore.sh`; row counts of every public table compared with the live database | 43 of 43 tables identical; checksum verified; a tampered checksum refused; scratch database dropped | Production, read-only for live data |
| 2026-12-06 | production | Nightly backup | found never running (root-owned `backup.log`); fixed ownership; cron's exact command line run as the service account with a minimal environment wrote `hub-20261205T184542Z.dump` | Production |
| 2026-12-06 | production | Port 80 exposure probe (`Host: inspection.neksdev.tech` over Tailscale) | HTTP 200: reachable without Cloudflare on LAN/Tailscale (K24) | Production, read-only |

Row-count comparison used for the restore check (run against both databases and diffed):

```sql
SELECT string_agg(table_name || '=' || (xpath('/row/c/text()', query_to_xml('SELECT count(*) AS c FROM public.' || quote_ident(table_name), false, true, '')))[1]::text, ' ' ORDER BY table_name)
FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE';
```

Not done (needs a person or hardware): physical USB activation, removal/reinsertion and restart; the same USB on two
real laptops; diagnostics on varied real laptops; owner visual review of every screen in both themes and at small
window sizes; ITMS staging. See [HUMAN_ASSISTANCE.md](HUMAN_ASSISTANCE.md).

### 2.1.1 release and deployment

| Date | Item | Result | Kind |
|---|---|---|---|
| 2026-12-06 | EXE `BBTech-Laptop-Tool-2.1.1.exe` | FileVersion 2.1.1.0, ProductVersion 2.1.1+18cba99 (tagged commit); SHA-256 `b1c9d2f5…b69f0dd8` | Build |
| 2026-12-06 | Secret scan of EXE and Hub package | no keys, env files, private keys or the local database password; packaged connection string empty | Automated |
| 2026-12-06 | GitHub pre-release v2.1.1 downloaded into an empty folder | `sha256sum -c SHA256SUMS.txt`: both files OK; downloaded EXE reports 2.1.1 | Release verification |
| 2026-12-06 | Hub 2.1.1 deployed | healthy after 2 s; migration 013 applied; endpoint checks as in INSPECTION_HUB_DEPLOYMENT.md | Production |
| 2026-12-06 | Release notes | v2.1.0 superseded by 2.1.1; v2.0.0 and v1.8.0 superseded because of the activation defect; v1.7.0 and v1.6.0 marked pre-Hub (v1.6.0 still carries GitHub's automatic "Latest" label, see HUMAN_ASSISTANCE) | Release |

### Backup verification (2026-12-06, after the 2.1.1 deployment)

| Item | Result | Kind |
|---|---|---|
| Nightly backup **through the cron daemon** (one-shot `/etc/cron.d` entry with the nightly command, 03:18; removed after) | cron ran it as `bbtech-inspection-hub`; `hub-20261205T191801Z.dump` + releases archive written; `sha256sum -c` OK | Production |
| Off-server copy with `offsite-pull.sh` to a separate PC over Tailscale | set `20261205T191801Z` copied, all checksums verified; a second run skips it | Production → separate machine |
| Restore of the off-server copy on that PC (PostgreSQL 17, scratch database) | 43 of 43 tables row-identical to the live database; scratch dropped | Separate machine |

### Production verification (2026-12-06, after nginx, backups and release)

| Check | Result |
|---|---|
| `/health`, sign-in page | 200 |
| Every dashboard page without a session (overview, employees, departments, General Testing, inspections, USBs, activations, backups, health, updates, sync) | 302 to sign-in |
| Sign-in with a wrong password | 401 |
| `/v1` and `/v2` USB routes, update metadata and file, `/v2/admin/usb` without or with an invalid key | 401 |
| Activation API (`POST /v2/usb/enroll`) with an invalid code | `INVALID_CODE` with the user-facing message (contract intact) |
| Foreign Host header (at the Hub) | 400 |
| HTTP → HTTPS 301; HSTS, CSP `default-src 'none'`, nosniff | present |
| Direct LAN / Tailscale access bypassing Cloudflare | 403 |
| Migrations | 13 applied (001–013) |
| ITMS relay | `itms.relay.enabled=false` |
| Update store | 2.1.1 published on `stable` (SHA-256 `b1c9d2f5…`, identical to the GitHub asset); 1.7.0 stays on `preview` |
| GitHub v2.1.1 | Latest; four assets re-downloaded, `sha256sum -c` OK; v1.0.0–v2.1.0 carry superseded notes |

Not done on production by Claude (owner actions): administrator sign-in, registering a real USB, creating an enrollment
code and activating a physical stick, recording a real inspection. Those flows are covered by server end-to-end tests
(AcceptanceScenario, UsbSyncEndToEnd) and by the real EXE against a local Hub with a **simulated** USB folder.

### 2.2.0 (2026-12-06): generated employee IDs, shared USBs, automatic sync, Hub layout

| Check | Result | Kind |
|---|---|---|
| Desktop/Core tests | 1114 passed | Automated |
| Server tests | 137 passed (new: RegistrationAndLayoutTests 14, AutomaticSyncTests 11) | Automated, real PostgreSQL |
| 25 simultaneous employee registrations | 25 distinct BBE IDs | Automated |
| Desktop sync client vs test Hub: start-up pass, offline start, reconnect with receipt, no duplicate, update offer | passed | Automated (real Hub, unreachable address for offline) |
| Hub pages in Light/Dark at 1400, 900 and 600 px | grouped navigation, Menu button under 860 px, tables scroll in their box, readable | Local Hub, headless Chrome screenshots |
| Employee registration through the form (local Hub) | BBE-0001, BBE-0002, BBE-0003 generated and shown in the confirmation | Local Hub |
| 2.2.0 EXE started from an empty folder | window opened, "Automatic sync every 15 minutes" logged, closed normally | This PC |
| Production deployment | backup `hub-20261205T201220Z` (checksums OK), v2.2.0 healthy after 1 s, 14 migrations; existing IDs `hubadmin`, `1234` unchanged; BBT-USB-0001 last sync filled from the sync log | Production |
| Production pages (administrator's own browser session, viewed only) | Employees: no ID field, new navigation; USB devices: no "Assigned to", last sync shown | Production |
| Production security | `/` 302, sign-in 200, pages signed out 302, wrong password 401, APIs without key 401, foreign host 400, HTTPS 301, direct access 403, relay off, other sites unchanged | Production |
| Not yet observed on production | registering a new employee through the live form; a 2.2.0 desktop syncing with the live Hub | Owner action |

### 2.3.0 (2026-12-13): new interface, sign-in and email, hardware history, touchpad test

| Check | Result | Kind |
|---|---|---|
| Desktop/Core tests | 1217 passed on Windows (.NET Framework 4.7.2) | Automated, GitHub Windows runner |
| Server tests | 200 passed | Automated, PostgreSQL 18 |
| Every desktop screen and test window, light and dark (53 each) | opened and drawn without an error; a sample reviewed by eye | Windows runner (build 26100, virtual machine without touchpad, battery, camera) |
| The program itself | opens, answers, closes normally | Same |
| Desktop sync client against the Hub: snapshot upload, receipt, requested scan, completion, detected change | passed | Automated, invented laptops |
| Hub pages: 25 pages in light, dark and phone width | all 200, no WCAG 2 A/AA finding from axe, no sideways scrolling, no console error | Headless Chromium, sample data |
| Hub workflows (find failed inspections, search, export, review a change, request a scan, return, keys) | 1 to 3 clicks each | Same |
| Migrations 015 and 016 on a restored copy of the production backup | applied; existing row counts and roles unchanged; Hub 2.2.0 still starts on the result | Local copy, deleted afterwards |
| Google sign-in, email | passed against stand-ins; **not** with real services | Automated |
| Real laptops, real USB stick, real touchpads and batteries | **not done** | Needs a person |

### 2.3.1 (2026-12-13): security and remote scans

| Check | Result | Kind |
|---|---|---|
| Desktop/Core tests | 1220 passed on Windows (.NET Framework 4.7.2), as administrator | GitHub Windows runner |
| Server tests | 207 passed | PostgreSQL 18, locally and on GitHub |
| nginx site file: no token or query in any log, referrer and upstream errors included | 5 of 5; the old file fails the same test | Private nginx, also in CI |
| Reset and confirm an email address: real Hub, SMTP receiver, nginx and browser | 10 of 10; no log contains a token or password | Local staging |
| ITMS sync against a real Hub: link, scan request twice, return twice, wrong key | one request, one return, key refused; key not in the Hub's log | Local, invented laptop |
| Real laptops, real Google sign-in, real email delivery, live ITMS | **not done** | Needs a person, credentials or a release |
