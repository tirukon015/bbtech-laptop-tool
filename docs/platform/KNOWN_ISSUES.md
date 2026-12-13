# Known issues

See `docs/IMPLEMENTATION_TRACKER.md`, section "Implemented but defective", for the defects inherited from v1.6.0. Issues found during implementation are added here.

| # | Issue | Found | Status |
|---|---|---|---|
| K1 | A drive whose only evidence is Windows reporting "Healthy" is shown as Healthy, with a reason saying the drive's own health values were not read. Owner may prefer Unknown. | 2026-12-05 | Open: owner decision |
| K2 | Two health scales coexist: `StorageHealthRules` (Critical below 50 %) and the HD Sentinel/native scoring (Critical below 20 %). | 2026-12-05 | Open: needs one agreed threshold |
| K3 | HD Sentinel history files can supply health from their last entry, which may be days old (matching is now by serial only). | 2026-12-05 | Open |
| K4 | HD Sentinel XML parsing of `Hard_Disk_Serial_Number` follows the documented element name; not checked against a real report. Serial last-8 matching only verified for the Micron fixture. | 2026-12-05 | Needs real hardware (H6) |
| K5 | The JSON export's `itms_payload` follows the intake format, but whether ITMS can import the export file directly is not verified (`itms_import_verified: false`). | 2026-12-05 | Needs ITMS staging (H1) |
| K6 | `docs/ITMS-LAPTOP-TOOL-CONTRACT.md` did not list the six SSD statuses or the system-drive flag. | 2026-12-05 | Closed: contract section "What the Laptop Tool sends" added |
| K7 | Agent worktree `.claude/worktrees/agent-a5b8bfd20f9e08625` and its branch remain locally (excluded from Git); merged in 04aa310. Not deleted without owner approval. | 2026-12-05 | Info |
| K8 | The tool sends test statuses `WARNING`, `COULD NOT CHECK` and `NOT TESTED`; the ITMS contract lists `PASS`, `FAIL`, `SKIPPED`, `NOT_RUN`. Whether ITMS accepts them is not verified. | 2026-12-05 | Needs ITMS staging (H1) |
| K9 | A theme change applies at the next start of the app (not immediately). | 2026-12-05 | By design (D22) |
| K10 | The Hub's foreign-Host refusal applies in the Production configuration only; a Development run accepts any Host (`healthcheck.sh` reports this check as failed locally). | 2026-12-05 | By design |
| K11 | Windows PowerShell 5.1 adds a byte-order mark when piping text to a program; the CLI now ignores it when reading a dashboard password. | 2026-12-05 | Fixed |
| K12 | The dark and light themes were checked by starting the app and reading its log; the screens have not been reviewed visually by a person. | 2026-12-05 | Open: owner review |
| K13 | The activation screen, department start, Finish Inspection picker and status bar were checked by unit/integration tests and by starting the EXE and reading its log; a person has not yet clicked through them on screen. | 2026-12-05 | Open: owner review |
| K14 | Existing USBs updated to 1.8 register the computer they run on at their first connection; with approval required (default) each needs one approval in Hub → Activations. | 2026-12-05 | By design (D25); switch approval off for the changeover if preferred |
| K15 | Some USB bridges report no hardware serial or the same serial for different sticks; then only the volume serial distinguishes sticks, and a false hold is released by an administrator. | 2026-12-05 | Known limit (D26) |
| K16 | Revocation reaches an offline USB only at its next connection; until then it works for the remaining offline allowance. | 2026-12-05 | By design (D27) |
| K17 | K9 superseded: a theme change now applies immediately (the main window is rebuilt; the current work screen reopens from the session, so an unsaved, unfinished test in progress may need repeating). | 2026-12-06 | By design (D36) |
| K18 | The 2.0 start screen, checklist runner and technician-code prompt were verified by automated tests, by starting the EXE in both themes and by window captures of the activation screen; the start screen after activation has not been clicked through by a person on real hardware. | 2026-12-06 | Open: owner review |
| K19 | An installed copy of the EXE finds a BBTECH USB plugged in **before** it starts; plugging the USB in later needs a restart of the app. | 2026-12-06 | Known limit |
| K20 | If the Hub's key directory is lost, stored Wi-Fi passwords cannot be decrypted: the Wi-Fi page shows "enter it again" and those networks are not delivered until re-entered. | 2026-12-06 | By design (D35) |
| K21 | The legacy Home screen (`HomeView`) was still in the code but no longer reachable from the start flow. | 2026-12-06 | Fixed in 2.1.1: removed |
| K22 | 1.8.0 and 2.0.0 could not activate a USB from the activation screen (thread error). Fixed in 2.1.0: use 2.1.0 for all new activations. | 2026-12-06 | Fixed in 2.1.0 |
| K23 | Desktop tabs in USB & Sync used the standard Windows tab look. | 2026-12-06 | Fixed in 2.1.1: themed tabs |
| K24 | nginx answered for the Hub on port 80 on the LAN and Tailscale interfaces and set X-Forwarded-Proto/For itself, so a direct request bypassed Cloudflare (HTTP 200 over Tailscale). | 2026-12-06 | Fixed 2026-12-06: the Hub's nginx site allows only the local tunnel (direct LAN/Tailscale now 403); other sites unchanged |
| K25 | Hub backups were kept only on the Hub server. An off-server pull (`deploy/inspection-hub/offsite-pull.sh`) now exists and a copy pulled to a separate machine restored with all 43 tables identical to live; it is **not yet scheduled** and the copies are not encrypted until a GPG public key is set. | 2026-12-06 | Partly fixed: owner to choose the permanent destination, schedule and encryption key |
| K26 | The admin API's acting user is a header on a shared admin key (audit attribution trusts it); sign-in lockout was per account only (per address too since 2.3.0). Only the Hub itself holds an admin key today. | 2026-12-06 | Open |
| K27 | Failed enrollment attempts are stored without a retention limit. | 2026-12-06 | Open (low) |
| K28 | The nightly Hub backup never ran: `backup.log` was root-owned, so cron could not append and the job did nothing. All earlier backups were manual. | 2026-12-06 | Fixed 2026-12-06; verified through the cron daemon itself (one-shot entry at 03:18, removed afterwards): backup written, checksums OK |
| K29 | Before the first sync the start screen shows the built-in department list (labelled as such); Hub pages still group history by department display name (the code is now stored, migration 013); the older `test_definitions` table still feeds the server-side QC gate alongside the versioned sets. | 2026-12-06 | Open (low) |
| K30 | A seal that fails to write is retried with the same inspection id while the app stays open; if the app is closed first, the results stay in the laptop's history but no sealed record is made for that inspection, so it never reaches the Hub; the tests must be run and saved again (a warning is logged). The failure itself is rare (USB removed or full at the moment of saving). | 2026-12-06 | Known limit |
| K31 | 2.3.0 desktop: touchpad input, key capture, the fuller hardware collection and a requested scan have not been run on a real laptop. The screens were opened on a Windows test machine without touchpad, battery or camera. | 2026-12-13 | Needs a supervised trial |
| K32 | Google sign-in and email are tested against stand-ins only; the live Hub has no Google or SMTP settings yet ([AUTHENTICATION-SETUP.md](../AUTHENTICATION-SETUP.md)). | 2026-12-13 | Needs credentials from the owner |
| K33 | ITMS does not call the hardware API yet; its side is described in [HARDWARE-HISTORY.md](../HARDWARE-HISTORY.md). | 2026-12-13 | Needs work in ITMS |
| K34 | nginx logs full addresses, including single-use links from Hub emails. They work once and expire, and the log is readable by administrators of the server only. | 2026-12-13 | Open (low): leave the query out of this site's log format |
| K35 | Hardware snapshots are compared with the one directly before. A part swapped around a scan that could not read it is not listed as replaced; compare the two good scans by hand. | 2026-12-13 | Known limit |
