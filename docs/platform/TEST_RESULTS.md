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
