# BBTech Laptop Tool and Inspection Hub 2.4.3

The first released version of the 2.4 line. It contains 2.4.0-rc1 and 2.4.2-rc2, which were release candidates
only, plus the Inspection Hub's seven-section interface. The version released before it is 2.3.1.

## What is new since 2.3.1

| Part | Change | Details |
|---|---|---|
| Hub | Seven sections with tabs, five-figure Dashboard, employee performance by reference, USB row actions | [HUB-MINIMAL-UI.md](HUB-MINIMAL-UI.md) |
| Hub | Laptop status, departments, Final QC, change approvals, API management | [RELEASE-2.4.2.md](RELEASE-2.4.2.md), [RELEASE-2.4.0.md](RELEASE-2.4.0.md) |
| Hub | Migrations 018, 019 and 020. All three only add tables, columns and a view | same |
| Desktop | No sidebar; Home with DETECT and TEST; inspections per laptop and department; direct sending to ITMS under Hub control | same |

The desktop program of 2.4.3 is the program of 2.4.2-rc2 with a new version number.

## Compatibility

- Hub 2.4.3 serves desktop 2.3.1, 2.4.0 and 2.4.2 unchanged: no USB route or record format changed.
- Desktop 2.4.3 needs Hub 2.4.2 or newer for department counts and the Final QC read-back.
- Every earlier Hub address still opens.

## ITMS: nothing is switched on by this release

There are two ways a laptop can reach ITMS. This release switches on neither.

| | Hub relay (since 1.7) | Direct sending from DETECT (2.4) |
|---|---|---|
| Sends | sealed inspections, from the Hub | the detected specification, from the laptop |
| Key | `Itms__ApiKey` in the server's environment file | entered in the Hub under API management, stored encrypted |
| Switched on by | `Itms__*` values on the server and "Send records to ITMS" in Settings | an integration in API management and "Allow direct ITMS submission" on each USB |
| Request id | the inspection's id | one id per detected laptop, kept for retries and the QR Code |
| Record in the Hub | `itms_outbox` | `itms_submissions` (outcome only) |

The two do not know of each other and use different request ids, so the same laptop sent both ways would arrive in
ITMS twice. **Use one of them only.** Which one is a decision for the owner; see the release report.

## Known limits

The limits of [RELEASE-2.4.2.md](RELEASE-2.4.2.md) still hold. The important ones:

1. The desktop program has not been run on a real laptop. Hardware readings, SSD health and the test windows are
   checked by automated tests and drawn on Windows by CI, not tried on real machines.
2. The EXE with tools was built on Linux and has not been started on Windows. The same source built on Windows by
   CI starts and draws every screen, but that build has no tools inside.
3. Nothing was sent to the real ITMS.
4. The EXE is not code-signed. Windows may warn.
5. Hard Disk Sentinel is commercial software. Do not publish the EXE with tools.
6. Hub: on a phone the USB table scrolls sideways inside its box. Only Chromium was used for the page checks.

## Putting the desktop program on USBs

Try it first on a new, empty USB and a real laptop ([HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md)). Only then
copy `BBTech Laptop Tool.exe` to staff USBs, or publish it to the Hub's update channel:
`BBTech.Api publish-release <exe> 2.4.3 stable "notes"` as the service account.
