# Requirements to implementation matrix (version 2.1.1, 2026-12-06)

Statuses: **Verified** = implemented and verified (automated tests and/or the real EXE / production check named) ·
**Implemented** = implemented, not fully verified · **Partial** · **Not implemented** · **Blocked** (external
dependency) · **N/A**. "Simulated" means a folder stood in for a USB or one computer for two; it is never counted as
physical testing. Open items refer to [KNOWN_ISSUES.md](KNOWN_ISSUES.md) (K-numbers) and
[HUMAN_ASSISTANCE.md](HUMAN_ASSISTANCE.md).

## Data model and identities

| Requirement | Status | Evidence |
|---|---|---|
| Stable internal ids for USB, computer, employee, department, inspection, laptop | Verified | [ARCHITECTURE.md §2](../ARCHITECTURE.md); server tests (Platform, ActivationAndDirectory) |
| Same inspection id on retry; idempotent upload; new id for a repeat inspection | Verified | PlatformApiTests, UsbSyncEndToEndTests, PlatformTwoTests (checklist new id), pending-seal retry keeps the id |
| Checklist/test configuration version **and hash** recorded per inspection | Verified | sealed in every record; stored as columns since migration 013 (DataModelTests) |
| The configuration the employee saw is the one recorded | Implemented | ChecklistView passes its own set to the sealer (2.1.1) |
| Restoring a checklist creates a new version | Verified | HubPagesTests (checklist restore) |
| Department stored by code (renames do not split history) | Partial | code stored and indexed (013); Hub pages still group by name (K29) |
| Employee history by permanent ref; name/number at the time sealed | Verified | server tests; StaffDirectory tests |

## Desktop workflow

| Requirement | Status | Evidence |
|---|---|---|
| Start: General Testing / Departmental Work; cross-department allowed | Verified | Core tests; real EXE (local Hub, simulated USB) |
| "Who performed this inspection?" with Go Back / Proceed Anyway | Verified | Core tests; real EXE dialog captured |
| No login, PIN, API key or address entry | Verified | activation screen = one code; HomeView/Settings removed; source review |
| Dark = black, Light = white, navy/blue accents, live switch | Verified | ThemeManager palette; real EXE in both themes |
| Four cards per row; sidebar hidden by default | Implemented | layout code; owner visual review pending (K18) |
| No unstyled legacy UI (tabs, scrollbars) | Implemented | themed TabControl/ScrollBar (2.1.1); owner visual review pending |
| Accessibility (automation names, keyboard) | Partial | names on navigation, checklist comments, employee list; no full screen-reader audit |
| Window sizes | Partial | captured at default and maximised; small-window review pending |
| Updates never during an inspection | Verified (code) | UpdateBlockedReason refuses install/undo on work screens (2.1.1) |

## Diagnostics

| Requirement | Status | Evidence |
|---|---|---|
| Six explicit states (Passed, Failed, Warning, Could not check, Not tested, Skipped) | Verified | TestStatus + InspectionOutcome tests |
| No fabricated RAM/SSD values; source shown; "Unknown (not reported)" | Verified (code, simulated) | HardwareDetector, SystemTestPanels; real-hardware run on varied laptops pending |
| Skip only where allowed, looked up by department code | Verified | PlatformTwoTests (2.1.1 fix: name ≠ code) |

## Hub-controlled configuration

| Requirement | Status | Evidence |
|---|---|---|
| New departments appear; disabled departments disappear | Verified (server) / Implemented (desktop) | directory tests; start screen rebuilds after sync, withdrawn session returns to start (2.1.1) |
| Missing configuration (no checklist yet) | Verified | DepartmentChecklist.Problems test |
| Offline cached configuration; hash-checked downloads | Verified | PlatformSyncClient tests |
| Invalid version / hash mismatch refused | Verified | hash mismatch keeps previous copy (tests) |
| Employee management only in the Hub | Verified | no desktop editing UI; Hub pages tests |

## USB lifecycle and activation

| Requirement | Status | Evidence |
|---|---|---|
| Valid / invalid / expired / reused codes; attempt limits | Verified | UsbEnrollmentTests, AcceptanceScenarioTests |
| Hub unavailable, timeout, bad response | Verified | ActivationRegressionTests (2.1.1) |
| Duplicate activation, revocation, re-issue/recovery | Verified | server tests (reissue, LOST, generation) |
| Activation UI thread defect cannot return | Verified | source rule test (fails on the 2.0.0 code) |
| Restart, USB removal/reinsertion, two laptops | Blocked | needs physical USB and two laptops (HUMAN_ASSISTANCE) |
| Suspended/lost USB refused on every API | Verified | SecurityReviewTests (`/v1` gate, 2.1.1) |

## Sync and delivery

| Requirement | Status | Evidence |
|---|---|---|
| Durable queue (records on the USB) | Verified | UsbSyncEndToEndTests (format/recover cycle) |
| Idempotent uploads and receipts | Verified | PlatformApiTests |
| Retry backoff | Verified | UploadBackoffTests, OneRefusedRecord test (2.1.1) |
| One bad record does not block the USB | Verified | UsbSyncEndToEndTests (2.1.1) |
| Failure states (RETRY / REJECTED / INTEGRITY) visible | Verified | ledger tests; Hub "Needs attention" |
| Backup status separate from ITMS status | Verified | DeliveryLedger tests |

## Backup and recovery

| Requirement | Status | Evidence |
|---|---|---|
| Nightly backup with checksums | Verified 2026-12-06 | was silently failing (K28); fixed and verified through the cron daemon (03:18 one-shot entry), checksums OK |
| **Restoration verified** | Verified 2026-12-06 | production backup restored into a scratch database; 43 of 43 tables row-identical to live; tampered checksum refused; scratch dropped |
| Disaster recovery documented | Verified | [DISASTER_RECOVERY.md](DISASTER_RECOVERY.md) |
| Off-host backup copy | Partial | `offsite-pull.sh`: checksum-verified copy to a separate machine, restored there with 43/43 tables identical; schedule, permanent destination and encryption key pending (K25, H12) |

## Hub, security, updates

| Requirement | Status | Evidence |
|---|---|---|
| Hub pages complete (overview, activations, USBs, employees, departments, General Testing, history, laptops, analytics, sync, backups, recovery, configuration, Wi-Fi, updates, ITMS, audit, health, settings) | Verified | HubPagesTests (every page opens) |
| Security review incl. dependency vulnerabilities | Verified | [SECURITY.md §2](../SECURITY.md); no vulnerable packages |
| nginx limited to the tunnel | Verified 2026-12-06 | direct LAN/Tailscale 403, Cloudflare route 200; other sites' status codes unchanged |
| Updates verified by SHA-256; previous kept; not during inspection | Verified | UpdaterAndFormatTests; 2.1.1 guard; 2.1.1 published to the production Hub's update store (stable, same SHA-256 as GitHub) |
| Code signing | Blocked | needs a certificate (owner) |

## Release, ITMS, documentation

| Requirement | Status | Evidence |
|---|---|---|
| v2.1.1 release (Latest, validation limitations in the title and notes) with EXE, Hub package, BUILD-INFO, install/activation guide, SHA256SUMS; verified by re-download | Verified 2026-12-06 | all four assets pass `sha256sum -c` after download |
| Superseded notes on every older release (2.1.0 … 1.0.0) | Verified | GitHub release pages |
| ITMS boundary: relay off, no credentials, ITMS untouched | Verified | `itms.relay.enabled=false`; no ITMS system changed |
| ITMS staging validation | Blocked | needs ITMS staging access and authorization |
| One authoritative architecture document; outdated docs marked historical | Verified | [ARCHITECTURE.md](../ARCHITECTURE.md), [docs index](../README.md) |
| Physical USB / two-laptop / varied hardware testing | Blocked | human (HUMAN_ASSISTANCE) |
