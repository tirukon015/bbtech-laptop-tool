# Human assistance required

Items that cannot be completed without the owner. Work continues on everything else.

| # | Needed | Why | Affects | Status |
|---|---|---|---|---|
| H1 | Laptop Tool API key for ITMS **staging** | To observe one real submission end to end | ITMS contract tests against staging | Open |
| H2 | Permission for a present-or-absent check of the ITMS service-role key in production | ITMS returns 503 to every tool submission when it is missing | ITMS delivery in production | Open |
| H3 | Approval to deploy the bbtech Inspection Hub (dedicated Linux user, database, systemd unit, Nginx site, Cloudflare hostname) | Production infrastructure change | Sync, backup, dashboard in production | Done 2026-12-05 (approved); change the `hubadmin` password after first sign-in |
| H4 | Approval for an ITMS extension, developed on staging | Detailed RAM/storage/SMART data stays in ITMS's raw record without it | ITMS inventory fields; QR-first upgrade rule | Open |
| H5 | Code-signing decision | Windows shows an unknown-publisher warning for an unsigned EXE | Release | Open |
| H6 | Physical laptops beyond one ThinkPad T14 Gen 3 (AMD, DDR5, SATA SSD, HDD, multi-drive, no battery) | Hardware compatibility cannot be claimed from one machine | Hardware validation | Open |
| H7 | Physical USB sticks and a handheld QR scanner | Formatting/recovery and QR scan tests on real devices | USB and QR acceptance tests | Open |
| H8 | Remaining UI reference screenshots (start screen, test in progress, results, admin, dashboard) | Visual direction for screens not yet shown | Final UI styling | Open |
| H9 | Decision to rotate or revoke the ITMS key(s) that older versions stored on USB sticks | Those copies may still exist on sticks in circulation; version 2 removes them when it starts, but a stick never started with it keeps its copy | ITMS security | Open: recommended to rotate |
| H10 | A copy of `TEST-Laptop.zip` (third-party toolkit) on the build PC | `builduild.ps1` needs it to bundle HD Sentinel, BatteryInfoView, Free PC Audit and the speaker video into the release EXE; it is not on this PC | Full single-file release build | Open |
