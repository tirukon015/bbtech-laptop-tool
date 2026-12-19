# BBTECH Laptop Tools: Architecture (authoritative)

> **Corrections as of 2.10.0 (2026-12-19).** The description below is of 2.1.1 and has not yet been rewritten. Where
> it differs, these are true today: since 2.4.0 the Laptop Tool sends inspections **directly to ITMS** when the Hub
> has authorised that USB, with the address and key fetched from the Hub (never stored on the USB); the Hub relay is
> an alternative path, and only one path sends for a USB. Connections (2.5.0 to 2.9.0) keep each system's address and
> encrypted key in the Hub. Sessions end after 2 hours unused (2.8.0). The database has 27 migrations. A USB
> registered with the Hub uses only `/v2` (2.10.0). The open items are listed in
> [ISSUE-REGISTER.md](ISSUE-REGISTER.md).

> **This is the single authoritative description of the system, version 2.1.1 (2026-12-06).** Where any other
> document disagrees with this one, this one is right and the other is out of date. Documents describing earlier
> designs (operator login, admin PIN, Settings window, desktop-to-ITMS sending, workstation API keys typed on the
> desktop) are marked *historical* at the top. Index of all documents: [README.md](README.md).

## 1. Components

```mermaid
flowchart LR
    subgraph USB["BBTECH USB (portable, one registration)"]
        EXE["BBTech Laptop Tool.exe<br/>(WPF, .NET Framework 4.7.2, single file)"]
        DATA["BBTech Data\\platform<br/>registration · encrypted credential · sealed inspections<br/>delivery ledgers · cached directory/config/test definitions/Wi-Fi"]
    end
    LAPTOP["Laptop being inspected<br/>(encrypted local journal of test history)"]
    subgraph HOST["Server (Ubuntu, systemd)"]
        CF["Cloudflare Tunnel (TLS)"] --> NGINX["nginx 127.0.0.1:80"] --> API["bbtech Inspection Hub<br/>ASP.NET Core 8, 127.0.0.1:5080"]
        API --> PG[("PostgreSQL<br/>bbtech_inspection_hub")]
        API --> REL["release store + backups<br/>/srv/data/bbtech-inspection-hub"]
    end
    ITMS["ITMS (separate system; not modified)"]
    EXE --> DATA
    EXE --> LAPTOP
    EXE -- "HTTPS, per-USB credential" --> CF
    API -. "relay: OFF until staging validation + authorization" .-> ITMS
```

| Component | Code | Role |
|---|---|---|
| Desktop app | `src/BBTech.LaptopTool` (UI), `src/BBTech.Core` (logic) | Runs inspections, seals records onto the USB, syncs with the Hub. No administration. |
| bbtech Inspection Hub | `server/BBTech.Api` | The only place for administration: USBs, activations, employees, departments, checklists, General Testing configuration, Wi-Fi, remote configuration, updates, audit, history, analytics, system health. Stores every inspection. |
| Database | PostgreSQL, migrations `server/BBTech.Api/Migrations/001…013` (embedded, applied at start, additive) | System of record for the Hub. |
| Deployment | `deploy/inspection-hub/` | systemd unit, nginx site, backup/restore scripts, publish script. |

The desktop never connects to PostgreSQL and never talks to ITMS.

## 2. Identities (stable internal IDs)

| Thing | Internal id (never changes) | Human-facing value (editable) |
|---|---|---|
| USB | `registration_id` `BBT-USB-NNNN` + `generation` (rises when re-issued) | label |
| Computer using a USB | `installations.installation_id`; computer reference = hash of hardware ids | computer name |
| Employee | `users.user_id` (sealed as `employee_ref`) | `employee_number` (generated `BBE-NNNN` since 2.2.0), name |
| Department | `departments.code` | display name |
| Inspection | `inspection_id` (UUID) + `revision` | – |
| Laptop | `laptop_id` from verified identifiers (serial/UUID rules, [DEVICE-IDENTITY.md](DEVICE-IDENTITY.md)) | manufacturer, model, serial |
| Checklist / test configuration | `test_definition_sets.version` + `sha256` | – |

**Inspection ids.** A Hardware inspection's id is the id of its "saved" event; a Software/QC inspection's id is the
QC decision's id; a departmental checklist gets a new id at each Finish. So retrying an upload, or re-writing a seal
that failed, reuses the same id (idempotent), and a repeat inspection of the same laptop always gets a new id.
A correction is a new **revision** of the same id; the server never overwrites a stored revision
(`PRIMARY KEY (inspection_id, revision)`; same id + revision + different content → 409).

Each record seals: the inspection id/revision, mode, work category (GENERAL / DEPARTMENTAL), department code and
name, the employee's ref, number and name *at that time*, department mismatch and its acknowledgement, the test
configuration version **and SHA-256** the employee saw, the remote configuration version, the USB registration and
generation, the laptop identity, components, and every test with a copy of its definition.

## 3. Desktop workflow

1. **Activation** (once per USB): the administrator creates a one-time enrollment code on the USB's Hub page; the
   employee enters it. The Hub returns a per-USB credential, stored encrypted on the USB. Nothing else is ever typed:
   no API key, server address, login or PIN. See [platform/USB-ENROLLMENT.md](platform/USB-ENROLLMENT.md).
2. **Start screen:** *General Testing* or *Departmental Work* (the departments the Hub publishes). Anyone may do any
   department's work.
3. **Work:** General Testing / Hardware dashboard (evidence-based diagnostics), Software/QC, or the department's
   Hub-published checklist.
4. **Finish:** "Who performed this inspection?" from the Hub's employee list. If that person is not registered in
   the work's department, a warning offers **Go Back** or **Proceed Anyway** (recorded as an acknowledged
   cross-department override). General Testing never raises a mismatch.
5. **Seal:** the record is canonical JSON with SHA-256, written to the USB with its delivery ledger.

UI: Light = white, Dark = black, navy/blue accents, chosen live; sidebar hidden by default; four cards per row on
wide windows; every control themed (no Windows-default tabs or scrollbars); automation names on controls.

### Diagnostics are evidence-based

Every value shown or sealed has a source. States: **Passed**, **Failed**, **Warning**, **Could not check**,
**Not tested**, **Skipped** (skip only where the department's configuration allows it). Unreported values are shown
as "Unknown (not reported)", never invented: RAM shows rated vs operating speed only as reported by SMBIOS/WMI; SSD
health only from the drive's own SMART/NVMe log.

## 4. Hub-controlled configuration

| What | Where it is managed | How it reaches the USB |
|---|---|---|
| Departments (code, name, workflow, active) | Hub → Departments | directory, hash-checked |
| Employees (ref, number, name, departments, active) | Hub → Employees (only there) | directory, hash-checked |
| Checklists per department; General Testing tests | Hub → Departments → Checklist; Hub → General Testing | test definition set: every publish (and every restore of an older version) creates a **new version**; hash-checked |
| Wi-Fi networks | Hub → Wi-Fi (passwords encrypted with ASP.NET Data Protection) | hash-checked, only to registered USBs |
| Remote settings, offline allowance, minimum version, retention | Hub → Remote configuration / Settings | heartbeat |

A USB applies a downloaded item only if its SHA-256 equals the one the heartbeat announced; otherwise it keeps its
cached copy. With no connection it works from the cache for the offline allowance (default 7 days). Disabled
departments and employees disappear at the next sync; a session in a department that has been disabled returns to
the start screen and cannot be finished under it. A department without a published checklist cannot be finished
("no checklist yet").

## 5. USB lifecycle

A USB is a **shared operational device**: it has no assigned employee; any active employee may use any active USB,
and each inspection records who performed it. REGISTERED (in Hub) → enrollment code → ACTIVE (credential issued) → used on any computer (each recorded in
`installations`; optional administrator approval and a per-USB computer limit) → SUSPENDED / LOST / RETIRED by an
administrator → or **re-issued** after formatting (same registration id, generation + 1, the old credential stops
working; records are recovered from the Hub). Codes: single use, 15-minute default expiry, hashed, 10 wrong
enrollment codes per client per 15 minutes, 5 wrong technician codes per USB per 15 minutes.

A suspended, lost, retired or identity-held USB, or one used on an unapproved computer, is refused on **both** API
versions (`/v2` InstallationGate, `/v1` LegacyUsbGate).

## 6. Sync and delivery

- **Automatic:** a full pass runs at start-up, after every saved inspection, when the network returns and every 15
  minutes (Hub setting, 5–60). Order: authorization (heartbeat; also sets the Hub's "last sync"), configuration,
  employees and departments, test definitions, Wi-Fi, uploads with receipts, events, ITMS status, cleanup, update
  metadata (offered only; installing is separate, verified and refused during an inspection). Offline, the cached
  copies stay in use and the status bar says so.
- **Queue:** the USB's sealed records are the queue; nothing is lost if the app closes, the laptop restarts or the
  connection drops.
- **Upload:** `POST /v2/inspections` with the sealed envelope. The server checks the hash, the USB named in the
  record and the credential, stores the record in one transaction, and only then returns a **receipt**
  (id, revision, SHA-256). The USB marks a record "backed up" only when the receipt matches exactly.
- **Idempotent:** the same record again returns the original receipt.
- **Failures:** classified RETRY (no answer, 5xx, 408, 429), REJECTED (other refusals) or INTEGRITY (hash/receipt
  mismatch). **Retry backoff** per record: 1, 2, 4 … minutes up to 30 for RETRY; daily for REJECTED/INTEGRITY.
  A refusal of one record (`USB_MISMATCH`, `NOT_YOUR_RECORD`, `USB_UNKNOWN`) never blocks the USB; only a refusal of
  the credential itself does.
- **Retention:** a local copy is removed only after a verified backup (and, if configured, ITMS acceptance).
- **Backup status is separate from ITMS status** in the ledger, on the USB and in the Hub.

## 7. ITMS boundary

The Hub holds an outbox per inspection and a relay that is **switched off** (`itms.relay.enabled = false`) and has
no ITMS credentials. It may be enabled only after staging validation and written authorization. No ITMS credentials
are on the desktop or the USB. Nothing in this system modifies ITMS's databases, credentials or configuration.
See [ITMS-LAPTOP-TOOL-CONTRACT.md](ITMS-LAPTOP-TOOL-CONTRACT.md).

## 8. Security

- TLS ends at Cloudflare; the tunnel reaches nginx on the same host, nginx reaches the Hub on 127.0.0.1:5080.
  nginx serves the Hub only to the tunnel (`allow 127.0.0.1; allow ::1; deny all` in the Hub's site); plain HTTP is
  accepted only from loopback; HSTS is sent; `AllowedHosts` is restricted.
- USB credentials: 256-bit, only their SHA-256 stored; never shown again after enrollment.
- Hub administrators: PBKDF2-HMAC-SHA256 (600,000 iterations; older hashes upgraded at sign-in), 8-hour sessions,
  HttpOnly + SameSite=Strict cookies, CSRF tokens on every form, lockout after 5 failures.
- Every Hub page and API route is authenticated except `/health`, the sign-in page and USB enrollment (by design).
  Ownership is checked on per-inspection operations. All page output is HTML-encoded; CSP `default-src 'none'`.
- Audit: every administrative change and every refused upload is in `audit_logs` / `usb_events`.
- Secrets live only in `/etc/bbtech-inspection-hub/hub.env` and the service account's `.pgpass` on the server, never
  in the repository, the EXE or the USB.
- Details and review results: [SECURITY.md](SECURITY.md).

## 9. Updates

Releases are uploaded to the Hub with their SHA-256. A USB downloads an offered version, checks size and SHA-256,
keeps the previous EXE for undo, and installs only with a Hub technician code. Updates and undo are **refused while
an inspection screen is open**. A minimum version can be enforced from the Hub.

## 10. Backup and recovery

- Nightly 02:30 (server time) `backup.sh`: `pg_dump` custom format + release store + SHA-256, archive checked with
  `pg_restore --list`, 14 kept. System health turns red when the newest backup is older than 36 hours.
- `restore.sh`: verifies the checksum, refuses ITMS-like names, non-empty targets (unless `ALLOW_OVERWRITE=yes` with
  the Hub stopped) and bad names; prints row counts after restoring.
- **Restoration is verified, not assumed**: a restore into a scratch database was compared table by table with the
  live database (all 43 tables identical) on 2026-12-06.
- Full procedure: [platform/DISASTER_RECOVERY.md](platform/DISASTER_RECOVERY.md).

## 11. Testing

Core tests (`tests/BBTech.Core.Tests`, .NET Framework) and server tests (`server/BBTech.Api.Tests`, against a
throwaway PostgreSQL), plus driving the real EXE against a local Hub. **Simulated** evidence (a folder standing in
for a USB, one computer standing in for two) is always labelled as such and never reported as physical testing.
Results: [platform/TEST_RESULTS.md](platform/TEST_RESULTS.md). Open items: [platform/KNOWN_ISSUES.md](platform/KNOWN_ISSUES.md).
