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
| K21 | The legacy Home screen (`HomeView`) is was still in the code but no longer reachable from the start flow. | 2026-12-06 | Fixed after 2.1.0: removed (Back on the activation screen no longer opens it) |
| K22 | 1.8.0 and 2.0.0 could not activate a USB from the activation screen (thread error). Fixed in 2.1.0: use 2.1.0 for all new activations. | 2026-12-06 | Fixed in 2.1.0 |
| K23 | Desktop tabs in USB & Sync used the standard Windows tab look. | 2026-12-06 | Fixed after 2.1.0: themed tabs |
