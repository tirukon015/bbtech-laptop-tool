# BBTech Laptop Tools: implementation tracker

> **Historical document.** It records an earlier design or review and is kept for the record. Operator logins, the admin
> PIN, the Settings window, workstation API keys typed on the desktop and sending from the desktop to ITMS no longer
> exist. The current system is described only in [ARCHITECTURE.md](ARCHITECTURE.md) (version 2.1.1).

Updated: 2026-12-05. Branch `impl/platform-v2`, created from tag `v1.6.0` (`2e446ce`). Nothing pushed.

Statuses: Not started, In progress, Implemented, Tested, Blocked, Awaiting approval.
"Tested" means automated tests pass. Real-hardware and simulated results are labelled separately.

## Phase 0: source audit and protection

| Item | Status | Evidence |
|---|---|---|
| Correct source identified | Tested | `v1.6.0` = `origin/fix/itms-integration-e2e` = `2e446ce`. Remote re-fetched 2026-12-05: no new commits. `origin/main` (`41438c8`) is two versions behind and is not the working source. |
| Working branch | Implemented | `impl/platform-v2` in a local clone. Baseline tag untouched. |
| Desktop app builds | Tested | `dotnet build` Release: 0 errors, 2 warnings (duplicate using). |
| Client tests | Tested | 829 passed, 0 failed (net472, 2 min 12 s). |
| Server tests | Tested | 29 passed, 0 failed against a private local PostgreSQL 17 cluster (see docs/platform/DECISIONS.md D6). |
| Architecture review compared with source | Implemented | Review revision 3, sections 1 to 31. Inventory below. |

## Implementation inventory

### Already implemented and verified (keep)

| Feature | Notes |
|---|---|
| Hardware readers (WMI, SMBIOS, NVMe and ATA SMART, battery) | Accurate on one real laptop (ThinkPad T14 Gen 3). Other hardware untested. |
| `TechnicalInventory` provenance model | Source, confidence, unit, reason per value. |
| RAM rated and configured speed collected separately; DDR5 recognised | In `InventoryCollector`; lost in the summary model. |
| QR encoder (versions 1 to 40) and compression helper | Compression is unused by the QR window. |
| Receipt-gated queue purge; hash-chained audit log | |
| Server API: idempotent ingestion, receipts, append-only tables | Never deployed; tests currently cannot run (above). |

### Implemented but incomplete

| Feature | Gap |
|---|---|
| ITMS payload | No test results, operator or real result; system drive not guaranteed first; detail only inside one nested block. |
| JSON export | Two summary files; no schema version, provenance, department or USB ID. |
| QR handover | Compact summary; no stable ID; nothing recorded. |
| Remote configuration | One unsigned bundle; server test ids that are not enum names are dropped. |
| Storage inventory | Firmware and partitions never filled; no NVMe link or SATA generation; drive serial not read back. |
| RAM inventory | No ECC, channel layout; summary shows one speed. |
| Battery | Voltage not collected. |
| Staff and departments | Eight hard-coded profiles; local list only. |
| Display test | Colour patterns are part of Display; no separate Screen Colour test. |

### Implemented but defective

| Defect | Location |
|---|---|
| Inspection history stored on the inspected laptop | `QcStoreService.cs:29-30` |
| Hardware-only inspection cannot be sent to ITMS (QC gate); untracked fallback bypasses everything | `ItmsTransmissionService.cs:202-230`, `ItmsSendWindow.cs:262-291` |
| Any 2xx stored as "ITMS received" | `HttpItmsConnector` |
| QR and API use different request IDs | `DetectionResult.cs:57`, `QcRepository.cs:613-614` |
| Fabricated SSD health ("100%", "OPTIMAL") and invented defaults | `ItmsIntegration.cs:296-302`, `SsdHealthModels.cs:160,219,228,315` |
| HDD can be classed as SSD; empty media type becomes "SSD" | `HardwareDetector.cs:543-554` |
| Stale HD Sentinel data matched by model name | `SsdHealthModels.cs:332-353` |
| SSD rescan returns cached result | `SsdHealthEngine.cs:36` |
| Only Storage can block a pass; keyboard passes with zero keys | `SystemTestPanels.cs:328-333` |
| ITMS key in a settings file on every USB | `ToolSettings`, `Crypto.cs:105-113` |
| Shared local admin PIN; change without old PIN; lockout in memory | `UserProfileSelectView.xaml.cs:129`, `SettingsWindow.cs` |
| Record lost from sync if the USB queue write fails | `InspectionManager.cs:286-290` |
| Unverified `tools` folder override | `ToolBundle.cs:57-58` |

### Not implemented

USB registration and identity; per-inspection record store on USB; six delivery states;
laptop identity on the server; server relay to ITMS; dashboard; formatting preparation and
recovery; circular storage (beyond queue purge); signed configuration and targeting;
application updates and rollback; administrator accounts and roles; configurable
Software/QC tests with versions; department mismatch record; light theme.

### Blocked by external ITMS changes

| Item | What ITMS would need |
|---|---|
| Detailed RAM, storage and SMART data as ITMS inventory fields | Promotion of nested fields (staging first) |
| Fuller payload replacing a compact QR scanned first | Upgrade rule for an unreviewed item under the same request ID |
| Machine-readable human acceptance | Key-authenticated status route |
| Per-USB ITMS keys | Key list instead of one shared key |

### Requires credentials or infrastructure approval

| Item | Needed |
|---|---|
| ITMS staging verification | A Laptop Tool API key for staging |
| ITMS service-role key check (production) | Permission for a present-or-absent check |
| Server deployment, hostname, Nginx, Cloudflare | Separate approval before any action |
| Code signing | Decision; no purchase made |

## Phase tracker

| Phase | Scope | Status |
|---|---|---|
| 0 | Source audit and protection | Tested |
| 1 | Core data model: inspection, laptop and USB identity; versioned schema; provenance; immutable records | Tested (`BBTech.Core.Records`, 129 unit tests) |
| 2 | Desktop: workflow, independent modes, hardware accuracy, SSD evidence, JSON, QR, ITMS payload | Implemented and tested: independent modes, six-test default + Advanced Testing (Camera, Microphone, Speaker, Network, Ports first), Screen Colour, results WARNING and COULD NOT CHECK, SSD/Battery cannot pass without a measurement, card grid (four per row) with light/dark themes. Not tested on physical hardware beyond one laptop (H6). |
| 3 | USB local storage and registration | Implemented and tested. Registration from the Hub's USB pages; the USB is enrolled with a one-time code in the desktop (USB & Sync → Recovery, or Settings). |
| 4 | Server foundation | Implemented and tested: migration 006, `/v2` API (inspections, USB registry, test definitions). Not deployed. |
| 5 | USB synchronisation | Implemented and tested end to end; background sync after each save and at the configured interval; USB & Sync status screen with Sync now. |
| 6 | Dashboard | Implemented and tested: overview, USB management and details, enrollment codes, revoke, analytics (hardware, QC, department, operator, model, USB), sync, ITMS, recovery history, configuration, updates, employees, audit, settings. Verified running locally. Not deployed (H3). |
| 7 | ITMS integration: relay, send workflow, staging contract, extension | Relay implemented and tested against a simulated ITMS (f0a1d6c); off by default. Blocked: real staging test (H1), reviewer status route (H4). |
| 8 | Formatting and recovery | Implemented and tested (end-to-end test with two USBs): pre-format check listing local-only records, recovery by enrollment code with hash-checked restore, events on the Hub. Not tested with a physical USB (H7). |
| 9 | Remote management and updates | Implemented and tested: versioned configuration (all / department / USB), hash-checked on the USB; releases with Hub-computed SHA-256, withdraw/rollback, verified download, install with undo. |
| 10 | Security, testing, deployment | Done: tests, secrets scan, deployed to https://inspection.neksdev.tech on 2026-12-05 with backups. |
| 11 | Hub-only registration, activation, department start, attribution at Finish (platform 1.8) | Implemented and tested: migration 011, computer activation and approval, USB identity hold, staff directory, Departments/Employees/Activations pages, PIN reset codes; desktop activation screen, department-only start, Finish Inspection picker with mismatch override, status indicators, automatic sync on network change, upload states, PIN lockout persistence. Not tested with physical sticks (H7) or by a person on screen (K13). |

## Migration and data-loss risks

- Existing history sits in `C:\ProgramData\BBTech\LaptopTool\qc.journal` on laptops that may have left the building. Only journals still reachable can be imported.
- Stored test results use `HardwareTest` enum names. New test definitions must keep those names readable.
- USB files are keyed from an app constant. The new store must read them once for import and never rewrite them in place.
- ITMS ignores a changed body under a known request ID. Changing how IDs are assigned must not re-send old records under new IDs.
- Laptops that showed "Healthy" from invented values will show Unknown after the SSD fixes.

## Progress log

| Date | Commit | What |
|---|---|---|
| 2026-12-05 | 6d1b1cc | Phase 1 data model: canonical JSON, identities, provenance, test definitions, sealed inspection, delivery ledger. |
| 2026-12-05 | ce78cb2 | Server v2: migration 006, sealed-inspection ingest with receipts, USB registry and reissue, versioned test definitions, ITMS outbox (queue only). |
| 2026-12-05 | 923aef7 | USB record store, circular cleanup, recovery, sync client; end-to-end save/sync/cleanup/format/recover test. |
| 2026-12-05 | 95090a1 | Desktop seals every completed hardware inspection onto the USB and syncs it. |
| 2026-12-05 | f0a1d6c | Server ITMS relay (staging only, off by default) and payload builder. |
| 2026-12-05 | 019e99d, c2597b5 | Dashboard: counting queries, admin API, sign-in, pages; 14 counting tests + 5 page tests. |
| 2026-12-05 | 77227bd | Desktop QR, JSON export and Send to ITMS from the sealed record. |
| 2026-12-05 | 04aa310 | Merged storage accuracy fixes; system-disk evidence carried into sealed records. |
| 2026-12-05 | dd2522b | Independent Hardware and Software/QC modes (no handover gate by default; migration 008). |
| 2026-12-05 | 224ebce | Six-test default checklist with Advanced Testing, Screen Colour test, "Save inspection" seals a Hardware record. |
| 2026-12-05 | 6a7c074 | USB enrollment with one-time codes (migration 009); desktop "Enroll this USB". |
| 2026-12-05 | 28c4c47 | Shared ITMS key removed from USBs; ITMS only through the server relay. |
| 2026-12-05 | 0d726e7, 6d9738d | Server and desktop branded **bbtech Inspection Hub**; public address from configuration (`Hub:PublicBaseUrl`, one desktop constant). |
| 2026-12-05 | ce3b22b | Deployment package prepared for `inspection.neksdev.tech` (not applied): systemd unit, Nginx site, tunnel snippet, env example, publish script. |
| 2026-12-05 | 2a7a7db | Hub operations: remote configuration, releases and updates, USB events, analytics and admin pages (migration 010). |
| 2026-12-05 | c5e72ad, 1f00994 | Desktop card grid and themes, WARNING / COULD NOT CHECK, USB & Sync screen (status, format check, recovery, updates), 18-step end-to-end test. |
| 2026-12-05 | bd89e0a | Local test setup, backup/restore/health-check scripts, contract and platform docs. |
| 2026-12-05 | 2bd1731 | Hub: departments, employee directory, computer activation, USB identity hold, PIN reset codes (migration 011). |
| 2026-12-05 | 46d1ccc | Desktop: activation gate, department-only start, performer chosen at Finish Inspection, status indicators, PIN hardening. |

### Remaining work, in order

1. Owner approvals: deploy the Hub (H3), ITMS staging key (H1), rotation of old ITMS keys (H9).
2. Physical checks: real USB sticks, formatting and recovery, QR scanner (H7); more laptop models (H6).
3. Owner decisions K1/K2 (drive health thresholds); ITMS acceptance of the statuses in K8.
4. Code signing (H5).

## Migration history (server, `server/BBTech.Api/Migrations`)

| No. | What | Data effect |
|---|---|---|
| 001–005 | v1 schema: workstations, operators, results, lifecycle, master data | Additive |
| 006 | v2: sealed inspections, receipts, USB registry, test definitions, ITMS outbox | Additive |
| 007 | Dashboard credentials and sessions | Additive |
| 008 | `require_handover_order = false`; Screen Colour test definition | Adds settings rows; changes the default to independent modes |
| 009 | USB enrollment codes (hash only) and failure log | Additive |
| 010 | Hub operations: USB sync log, remote configurations (versioned), app releases | Additive |
| 011 | Departments (workflow, active), installations, USB hardware evidence and hold, PIN reset codes, performer department and override, activation settings | Additive; Delivery department made inactive |

## Platform 2.0 (2026-12-06): website-centric administration

| Requirement | Status | Where |
|---|---|---|
| Hub is the only administration system; no desktop admin screens, PIN or key entry | Done | `SettingsWindow` removed; `TechnicianGate.cs`; DECISIONS D30–D31 |
| Portable USBs; binding optional; USB and computer identities separate | Done | `ActivationPolicy`, `HubActivation.cs`, migration 012; acceptance test |
| Automatic onboarding with a one-time code; unknown USB cannot self-register | Done | Activation screen; `UsbEnrollment`; acceptance test step 3 |
| General Testing / Departmental Work start screen, 4 cards per row | Done | `StartViews.cs` (`StartView`) |
| Hub-configured department checklists | Done | `HubWork.cs`, `HubWorkPages.cs`, `DepartmentChecklist.cs`, `ChecklistView.cs` |
| Finish attribution with the owner's mismatch wording; General Testing records the performer | Done | `FinishInspection`, `FinishAttribution` |
| Editable employee ID with preserved history | Done | `users.employee_number`, `employee_ref` |
| Automatic two-way sync incl. test configuration and Wi-Fi | Done | `PlatformSyncClient` sync pass |
| Hub pages: General Testing, checklists, inspection history, employee history, server backups, Wi-Fi, storage, technician codes, theme | Done | `HubWorkPages.cs`, `Program.cs` |
| Black/white themes on desktop and Hub; live theme switching | Done | `Theme.xaml`, `ThemeManager.cs`, `DashboardWeb.cs` |
| Physical USB/laptop testing, owner visual review | Pending (human) | KNOWN_ISSUES K18 |
