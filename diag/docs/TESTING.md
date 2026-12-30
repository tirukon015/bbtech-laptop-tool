# Tests

## Results, 2026-12-30

| Test | Kind | Result |
|---|---|---|
| Rules, checklists, payload, queue, server (58) | Automated | Passed |
| ITMS payload against the Windows program's own code: keys, order, values, identity hashes | Automated | Passed |
| Payloads of 7 Mac types against ITMS's own validation code (`inventoryms`, main) | Automated, once | Passed |
| DIAG with the real Hub code and a test database: enrolment, permission, sending, test events, withdrawal | Automated, mock ITMS | Passed |
| Whole inspection, offline, lost answer, refused key, forged report, MacBook, iMac and Mac mini, Intel and Apple silicon (12 tests in 2 browsers) | Automated, simulated Mac data, Chromium and WebKit (Safari's engine) | Passed |
| Mac agent: 8 unit tests, build, start, report read by the website's code | Automated on **virtual** Macs, Apple silicon and Intel | Passed |
| Installed service on the server: sign-in to queued inspection | Automated, simulated Mac data | Passed |

**Not tested:** any physical MacBook, iMac or Mac mini; real Safari with the installed agent; battery, SMART, camera, Touch ID and Activation Lock
values from real hardware; an installer signed by Apple; a real submission to ITMS (staging or production).

## Owner's checklist (about 30 minutes, one MacBook and one iMac or Mac mini)

Connect DIAG to ITMS **staging** first.

1. Install the agent, open it once, open DIAG in Safari (normal window), sign in, start an inspection.
2. Press **Read and check this Mac** and allow Safari to open BBTECH DIAG. The report must return by itself within a minute.
3. Compare serial number, model, memory and storage with **About This Mac**, and cycle count and condition with **System Information, Power**.
4. Look at the drive health. "Not available" is acceptable; a wrong number is not.
5. On the iMac or Mac mini: Battery must be under "Not applicable".
6. Run keyboard, trackpad, both screen tests, speakers, microphone and camera. Try Pass on a keyboard with keys missing: it must be refused.
7. Add a defect with a photo, a service record and a grade.
8. Switch Wi-Fi off, press **Save and send when online**, close Safari, open it again: the inspection must be there. Switch Wi-Fi on: it is sent.
9. In ITMS staging, compare the request with the screen. Press send again: there must be no second request.
10. Print the report. Then use **Remove data from this computer**.
