# BBTech Laptop Tool and Inspection Hub 2.4.0 — release candidate 1

Built from branch `feat/v2.4.0`. Version 2.3.1 is untouched: tag `v2.3.1`, its release files and the deployed Hub
are as they were. Nothing in this release candidate has been deployed, and no staff USB was changed.

## What is new

**Desktop**
- Home shows two modules, **DETECT** and **TEST**, and a status line: version, activation, connection, last sync,
  permission to send to ITMS, laptops waiting. No settings and no API fields.
- TEST leads to **General Testing** or **Departmental Testing** (Hardware, Software, QC, and the departments set up
  in the Hub). General Testing saves its own result and never makes a QC decision.
- DETECT: **Send to ITMS** sends directly to ITMS again, under the Hub's permission, before or after QC. Waiting
  laptops are kept on the USB and retried. See [ITMS-DIRECT-SUBMISSION.md](ITMS-DIRECT-SUBMISSION.md).
- DETECT: `46 �C` is fixed; Brand, Product Family, Model, Generation, Processor and Processor Generation are separate
  fields; each drive lists health, wear, remaining life, power-on time, temperature, SMART status, source and
  reading time. A value the drive does not report is shown as not reported, never estimated.
- QC PASS can be recorded only by a QC approver. QC FAIL stays open to everyone.
- The bundled tools (Hard Disk Sentinel, BatteryInfoView, Free PC Audit, speaker test video) are back in the
  "with tools" package. 2.3.1 was released without them.
- A translation layer for new screens ([LOCALIZATION.md](LOCALIZATION.md)). English only for now.

**Inspection Hub**
- **API management** and the per-USB switch **Allow direct ITMS submission** (off by default).
- **Laptop status**, **QC approvals**, **E-commerce Final QC**, **Change approvals**, and status plus full history on
  every laptop's page. See [LAPTOP-STATUS-AND-FINAL-QC.md](LAPTOP-STATUS-AND-FINAL-QC.md).
- Migrations 018 and 019, additive only.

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
7. **Final QC is recorded in the Hub.** The final check inside the desktop program is not yet sent to the Hub.
8. **Software has no status of its own** in the Hub: it is part of the Software/QC inspection.
9. **Hardware changes are recorded by hand.** A change the Hub detects from scans is listed in Hardware history but
   does not create an approval request by itself.
10. **Languages:** only new screens are ready for translation; no second language is included.
11. The desktop's own lifecycle panel still shows the laptop-local view, which can differ from the Hub's status.
12. Hard Disk Sentinel is commercial software. Check that BBTech's licence covers use from USB sticks on many
    laptops before giving the "with tools" EXE to more people. Do not publish that EXE on the public repository.
    See [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

## Files

In `dist/release-2.4.0-rc1/` on the build machine (not in Git):

| File | Use |
|---|---|
| `BBTech Laptop Tool.exe` | Desktop with tools (about 52 MB). **This is the one to test.** |
| `BBTech-Laptop-Tool-2.4.0-rc1-no-tools.exe` | Desktop without tools (about 2.5 MB) |
| `bbtech-inspection-hub-2.4.0-rc1-linux-x64.tar.gz` | Hub, self-contained for Linux x64 |
| `SHA256SUMS.txt`, `BUILD-INFO.txt`, `INSTALL-AND-TEST.txt` | Checksums, build facts, these instructions |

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
4. Start `./BBTech.Api`. It creates the tables itself (migrations 001 to 019).
5. Publish it under its own HTTPS name (a second nginx server block or tunnel hostname). The desktop program accepts
   only HTTPS.
6. Open `/dashboard`, create the first administrator (it becomes Super Admin), then a second administrator for
   change approvals.

### 2. Desktop

1. Check the file: `Get-FileHash ".\BBTech Laptop Tool.exe" -Algorithm SHA256` must equal `SHA256SUMS.txt`.
2. Copy `BBTech Laptop Tool.exe` to the empty stick. Windows may warn (the EXE is not code-signed).
3. Test Hub: USB devices → Register a USB → Create enrollment code.
4. Start the EXE from the stick. On the activation screen open **Advanced: Hub address**, enter the test Hub's
   address, confirm, type the code, **Activate**.

### 3. What to try

- **Home:** two modules; the status line shows "Send to ITMS: Not allowed".
- **DETECT:** fields, SSD details, temperature sign, battery, Copy, Export CSV/JSON, QR Code.
- **Send to ITMS without permission:** the window says not allowed; nothing is sent.
- **API management** (test Hub, Super Admin): enter the address and credential of an ITMS **test or staging**
  system, set the environment, enable, **Test connection**. Then on the USB's page **Allow direct ITMS
  submission** with a reason. In the program: Send to ITMS → "Received by ITMS". Send again: already received.
  Pull the network cable and send another laptop: "Waiting"; reconnect and sync: it goes out.
- **Withdraw the permission:** the next sending is refused.
- **TEST → General Testing:** run a few checks, save; the Hub lists it as General Testing and the laptop's status
  does not move.
- **TEST → Departmental Testing → Hardware:** finish an inspection; the Hub shows "Waiting for Software and QC".
- **QC:** try QC PASS as an employee who is not a QC approver (refused), then as an approver → "Waiting for Final QC".
- **Hub → E-commerce Final QC:** the QC person is not offered; fail one item (rework), then pass → "Ready for sale".
- **Hub → laptop page → Record a hardware change:** you cannot approve it yourself; the second administrator
  approves → "Recheck after hardware change".
- **Sync:** USB & Sync shows what is waiting; work offline, reconnect, watch it upload.

## Production steps that need your approval (none was done)

1. Deploy Hub 2.4.0 to the live Inspection Hub (applies migrations 018 and 019; take the nightly backup first).
2. Enter the live ITMS address and credential in API management and enable the integration.
3. Grant **Allow direct ITMS submission** to chosen USBs.
4. Mark QC approvers (otherwise the QC department's employees are the approvers).
5. Publish desktop 2.4.0 to staff USBs (Hub → Updates, or copy the EXE).
6. Merge `feat/v2.4.0` into `main`, tag `v2.4.0`, publish the release (without the "with tools" EXE).
7. Optional, in ITMS: replace the shared key after the test period.

## Going back

Desktop: copy the 2.3.1 EXE back; USB data is compatible. Hub: redeploy the 2.3.1 package; it ignores the new
tables and columns. To remove them, run the undo statements at the top of migrations 019 and 018.

## Tests run for this release candidate

| What | Result |
|---|---|
| Hub tests (Linux, PostgreSQL 17) | 219 of 219 passed |
| Core tests on Linux (mono) | 1235 passed; 10 need Windows and are run by CI |
| Core tests, start check and screen drawing on Windows (CI, pull request 5, build without tools) | Passed |
| Migrations 018 and 019 on a 2.3.1-level database with data | Rows kept; undo statements work |
| Direct ITMS sending end to end (Hub permission → key in memory → stand-in ITMS → outcome in Hub → rotation → withdrawal) | Passed (automated) |
| Hub package | Started against an empty database; sign-in page and health answered |
| Real laptop, real ITMS, with-tools EXE on Windows | **Not tested** |
