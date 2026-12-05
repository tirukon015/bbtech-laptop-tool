# Known issues

See `docs/IMPLEMENTATION_TRACKER.md`, section "Implemented but defective", for the defects inherited from v1.6.0. Issues found during implementation are added here.

| # | Issue | Found | Status |
|---|---|---|---|
| K1 | A drive whose only evidence is Windows reporting "Healthy" is shown as Healthy, with a reason saying the drive's own health values were not read. Owner may prefer Unknown. | 2026-12-05 | Open: owner decision |
| K2 | Two health scales coexist: `StorageHealthRules` (Critical below 50 %) and the HD Sentinel/native scoring (Critical below 20 %). | 2026-12-05 | Open: needs one agreed threshold |
| K3 | HD Sentinel history files can supply health from their last entry, which may be days old (matching is now by serial only). | 2026-12-05 | Open |
| K4 | HD Sentinel XML parsing of `Hard_Disk_Serial_Number` follows the documented element name; not checked against a real report. Serial last-8 matching only verified for the Micron fixture. | 2026-12-05 | Needs real hardware (H6) |
| K5 | The JSON export's `itms_payload` follows the intake format, but whether ITMS can import the export file directly is not verified (`itms_import_verified: false`). | 2026-12-05 | Needs ITMS staging (H1) |
| K6 | `docs/ITMS-LAPTOP-TOOL-CONTRACT.md` does not yet list the six SSD statuses or `is_system_disk`. | 2026-12-05 | Open: doc update |
| K7 | Agent worktree `.claude/worktrees/agent-a5b8bfd20f9e08625` and its branch remain locally (excluded from Git); merged in 04aa310. Not deleted without owner approval. | 2026-12-05 | Info |
