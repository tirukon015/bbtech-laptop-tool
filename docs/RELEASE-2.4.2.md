# BBTech Laptop Tool and Inspection Hub 2.4.2 — release candidate

Built from branch `design/v2.4.0-minimal-ui` (pull request 6 into `feat/v2.4.0`). It contains everything of
2.4.0-rc1 plus the design correction, inspections per laptop and department tracking. There is no 2.4.1.
Version 2.3.1 is untouched: tag `v2.3.1`, its release files and the deployed Hub are as they were. Nothing in this
release candidate has been deployed, and no staff USB was changed.

## What is new since 2.4.0-rc1

**Desktop: the design correction**
- No sidebar. The top bar has **Back** (top left, also Alt+Left), the logo, the page title, one status and a
  **More** menu (Wi-Fi, USB & Sync, theme, About). Back returns to the screen you came from.
- Home shows exactly two modules, **DETECT** and **TEST**, and one quiet status line.
- TEST → **General Testing** or **Departmental Testing** → Hardware, Software, QC, E-Commerce. Tests are tiles;
  the laptop's specification is one line that opens on request.
- DETECT: the laptop's name and serial, the key values, then detail areas that open on request (System, Processor,
  Memory, Graphics, Storage, Battery, Display, Windows and firmware, Network, Diagnostic tools). Actions: Send to
  ITMS, Detect again, Copy, Export (CSV, JSON), QR Code, History, **Start inspection** (opens TEST).

**Desktop: inspections and departments**
- A laptop is the master asset; an **inspection** is one pass through the departments. Every work screen shows
  the inspection number, a **Latest** mark, and the state of Hardware, Software, QC and E-Commerce: Pending,
  In progress, Completed or Failed: rework, with who completed it and when.
- Hardware and Software are completed by their own **Save inspection** (Software has its own now). QC is completed
  only by the QC decision of a QC approver. One department never completes the laptop: the inspection is complete
  when Hardware, Software and QC are completed; a failed department makes it Failed.
- **Save as new inspection** (every work screen, and History): a new inspection with its own ID for the same
  laptop, linked to the previous one. It asks who starts it and why. Nothing is copied: all departments start
  Pending. Earlier inspections and all their records stay unchanged and listed in History.
- A test run again after saving reopens the department until it is saved again; the earlier result stays.
- General Testing never counts for a department. This now also holds for General Testing saved by 2.4.0 or older,
  which the program recognises from the sealed General Testing inspections on the USB.
- QC PASS by someone who is not a QC approver is refused in the Finish dialog and again when saving.
- A Hardware save after rework of one test now describes the whole laptop (tests not run again keep their latest
  result of the same inspection), so the Hub no longer shows "in progress" after a completed rework.

**Inspection Hub**
- **Laptop status** and the Overview show a **Departments** table: laptops per department and state, counted from
  each laptop's latest inspection. Every figure opens its list. The list has a column per department.
- A laptop's page shows the inspection number, each department's state and record, and all inspections of the laptop.
- The tool reports a new inspection, a saved Software inspection and the E-Commerce delivery check to the Hub
  (`POST /v2/laptops/work-events`), and reads the Hub's view of the laptop on the bench, including a Final QC entered
  in the Hub (`GET /v2/laptops/work-status`). Both are new; no existing route or record format changed.
- Migration 020, additive: one new table; the status view gets new columns and counts only the latest inspection.

## How the tool and the Hub agree

Both work out the states from the same saved records with the same rules (checked by an automated test that runs
the tool's own code against a real Hub):

| Department | Completed by | Failed when |
|---|---|---|
| Hardware | Hardware "Save inspection" with every required test passed | a test failed |
| Software | Software "Save inspection" with every required test passed; without one, by the QC PASS | a test failed |
| QC | QC PASS by a QC approver | QC FAIL |
| E-Commerce | the later of: delivery check in the tool, Final QC in the Hub | hold, or Final QC failed |

The Hub knows only work that was saved and synced. Unsaved work shows as "In progress" in the tool and "Pending"
in the Hub until it is saved. "Ready for sale" in the Hub still needs the Hub's Final QC by a different employee.

## Known limits — read before relying on it

1. **Not run on a real laptop.** As with 2.3.x. Hardware readings, the tools and every test window need a check on
   real machines ([HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md)).
2. **The "with tools" EXE was built on Linux and has not been started on Windows.** The same source built on Windows
   by CI is started and every screen is drawn there, but that CI build has no tools inside.
3. **Nothing was sent to the real ITMS.** Sending was tested against a stand-in that answers like ITMS. The first
   real sending must be done by you, with a test laptop record, after you enter the credential.
4. **One shared ITMS key.** Withdrawing a USB's permission stops the program, not a copy of the key. If a permitted
   USB may be lost: withdraw the permission and replace the key.
5. **Employee identity is chosen, not verified.** PIN is deferred, as agreed. Approvals in the Hub (Final QC entry,
   change approvals) are tied to the signed-in Hub account, which is verified.
6. **Change approval needs two Hub accounts.** With one administrator account, a recorded change can never be approved.
7. **Desktop 2.4.2 with an older Hub:** inspections and departments work on the USB; the notes for the Hub (new
   inspection, Software saved, delivery check) wait on the USB until the Hub is 2.4.2. Send to ITMS needs Hub 2.4.0.
8. **Inspections of a laptop are told apart per USB journal.** A new inspection started on one USB reaches other
   USBs' view only through the Hub's status, not their local history.
9. **General Testing from 2.4.0 or older** is recognised only while its sealed inspection is, or once was, on this
   USB with 2.4.2 running. On another USB such results are not in the local history at all.
10. **Hardware changes are recorded by hand** in the Hub. A change the Hub detects from scans is listed in Hardware
    history but does not create an approval request by itself.
11. **Languages:** only new screens are ready for translation; no second language is included.
12. Hard Disk Sentinel is commercial software. Check that BBTech's licence covers use from USB sticks on many
    laptops before giving the "with tools" EXE to more people. Do not publish that EXE on the public repository.
    See [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

## Files

In `dist/release-2.4.2-rc1/` on the build machine (not in Git):

| File | Use |
|---|---|
| `BBTech Laptop Tool.exe` | Desktop with tools (about 52 MB). **This is the one to test.** |
| `BBTech-Laptop-Tool-2.4.2-rc1-no-tools.exe` | Desktop without tools (about 2.5 MB) |
| `bbtech-inspection-hub-2.4.2-rc1-linux-x64.tar.gz` | Hub, self-contained for Linux x64 |
| `SHA256SUMS.txt`, `BUILD-INFO.txt`, `INSTALL-AND-TEST.txt`, `RELEASE-NOTES.md` | Checksums, build facts, instructions, these notes |
| `DEPENDENCIES-AND-LICENCES.txt` | Everything bundled, with its licence |
| `screenshots/` | Every main screen, light and dark, drawn by the Windows build |

The desktop program is **one EXE**. Copy only the EXE; it creates its `BBTech Data` folder beside itself.

## How to test safely

Use a **new, empty USB stick** and a **test Hub**. Do not copy the EXE onto a stick staff use, and do not point a
staff stick at the test Hub.

### 1. Test Hub (on the server, beside the live one)

Needs your approval because it is done on the server; it does not touch the live Hub or its database.

1. Create an empty database and role, for example `bbtech_hub_test`.
2. Unpack the Hub package into its own folder, for example `/srv/apps/bbtech-inspection-hub-test/`.
3. Give it its own environment file with `ConnectionStrings__Postgres` for the test database, its own
   `Hub__KeyDirectory` and `Hub__ReleaseStore`, `Hub__PublicBaseUrl` with the test address, and its own port
   (`ASPNETCORE_URLS=http://127.0.0.1:5081`). Leave the `Itms__*` lines empty.
4. Start `./BBTech.Api`. It creates the tables itself (migrations 001 to 020).
5. Publish it under its own HTTPS name (a second nginx server block or tunnel hostname). The desktop program accepts
   only HTTPS.
6. Open `/dashboard`, create the first administrator (it becomes Super Admin), then a second administrator for
   change approvals. Register employees for Hardware, Software, QC and E-Commerce.

### 2. Desktop

1. Check the file: `Get-FileHash ".\BBTech Laptop Tool.exe" -Algorithm SHA256` must equal `SHA256SUMS.txt`.
2. Copy `BBTech Laptop Tool.exe` to the empty stick. Windows may warn (the EXE is not code-signed).
3. Test Hub: USB devices → Register a USB → Create enrollment code.
4. Start the EXE from the stick. On the activation screen open **Advanced: Hub address**, enter the test Hub's
   address, confirm, type the code, **Activate**.

Without a Hub the program starts and DETECT works, but tests cannot be saved (it stays "Not activated").

### 3. What to try

- **Look:** Home has two modules; no sidebar anywhere; Back (and Alt+Left) returns to the previous screen; More holds
  Wi-Fi, USB & Sync, theme and About. Try the dark theme.
- **DETECT:** name and key values; open and close the detail areas; Copy, Export CSV/JSON, QR Code, History.
- **Send to ITMS without permission:** the window says not allowed; nothing is sent. With a test ITMS: see
  [ITMS-DIRECT-SUBMISSION.md](ITMS-DIRECT-SUBMISSION.md).
- **TEST → General Testing:** run a few checks, save; the Hub lists it as General Testing and no department moves.
- **Hardware:** run the six tests, **Save inspection**, choose the employee. Hardware shows Completed with the
  employee and time; Software and QC stay Pending; the inspection is "In progress". Hub → Laptop status shows the same.
- **Software:** run the tests, **Save inspection**. Software Completed; QC still Pending.
- **QC:** finish the checklist; try QC PASS as an employee who is not a QC approver (refused, nothing saved), then
  as an approver. All departments Completed. Try QC FAIL on another laptop: Failed: rework, and never "completed".
- **Restart** the program and detect the same laptop: every state is as before.
- **Save as new inspection** (work screen or History): confirm, choose who, give the reason. Inspection 2 with
  Latest; all departments Pending; History lists inspection 1 unchanged with its results. The Hub's laptop page
  shows "Inspection 2" and "All inspections of this laptop".
- **Hub → Laptop status:** the Departments table; click a figure to see its laptops.
- **Hub → E-commerce Final QC:** the QC person is not offered; pass it. After the next sync the tool shows
  E-Commerce Completed (Final QC in the Hub).
- **Offline:** pull the network, save a Software inspection and start a new inspection; USB & Sync shows what is
  waiting; reconnect: the Hub catches up.

## Production steps that need your approval (none was done)

1. Deploy Hub 2.4.2 to the live Inspection Hub (applies migrations 018, 019 and 020; take the nightly backup first).
2. Enter the live ITMS address and credential in API management and enable the integration.
3. Grant **Allow direct ITMS submission** to chosen USBs.
4. Mark QC approvers (otherwise the QC department's employees are the approvers).
5. Publish desktop 2.4.2 to staff USBs (Hub → Updates, or copy the EXE).
6. Merge pull request 6 into `feat/v2.4.0`, then pull request 5 into `main`, tag `v2.4.2`, publish the release
   (without the "with tools" EXE).
7. Optional, in ITMS: replace the shared key after the test period.

## Going back

Desktop: copy the 2.3.1 EXE back; USB data is compatible (2.3.1 ignores the new records and files). Hub: redeploy
the 2.3.1 package; it ignores the new tables and columns. To remove them, run the undo statements at the top of
migrations 020, 019 and 018, in that order.

## What was checked

| Check | Result |
|---|---|
| Hub tests (PostgreSQL 17), including departments, new inspection, tool/Hub agreement, migration 020 undo and reapply | see BUILD-INFO.txt |
| Core tests on Linux (the rest run on Windows only) | see BUILD-INFO.txt |
| Core tests, start check, QC PASS refusal and every screen drawn in light and dark on Windows (CI, build without tools) | see BUILD-INFO.txt |
| Migrations 001 to 020 on an empty database and 020 on a database with 2.4.0 data | see BUILD-INFO.txt |
