# Release 2.12.1: faster start and sending, new Send to ITMS window (Laptop Tool only)

State on 2026-12-21: built and tested by CI; **not published on GitHub** (no release, no tag) at the owner's request.
The Hub in production runs this version since 2026-12-21 (docs/platform/INSPECTION_HUB_DEPLOYMENT.md). Downloads:
`https://inspection.neksdev.tech/downloads/laptop-tool/2.12.1/` (`BBTech-Laptop-Tool-2.12.1.exe`,
`BBTech-Laptop-Tool-2.12.1-win-x64-portable.zip`, `SHA256SUMS.txt`). The Windows program is not code-signed
([CODE-SIGNING.md](CODE-SIGNING.md)).

## What was slow, and what changed

**Start ("Checking activation…")**

* The window waited for a complete sync pass before it showed anything: the heartbeat, every record still to
  upload, the update check, the ITMS connection details. On a USB with nothing to upload that is at least three
  requests one after the other, each on a new connection. Offline, it waited up to 30 seconds for the first one.
* Before that, the computer and the stick were identified with nine WMI queries one after the other, the last of
  them a walk through the partition associations.
* Now: a USB that the Hub confirmed before, and that the administrator's offline rule still allows on this stick
  and computer, opens from that saved activation. The Hub is asked in the background and its answer is acted on as
  soon as it arrives, before any upload. A USB that was suspended, revoked, lost, or held for another stick is
  stopped at that moment. Until then the header shows "Confirming…".
* A USB that may not work offline (allowance used up, "online at every start", another stick, another computer
  where computers are bound, never confirmed) asks the Hub first, with one request and a 12 second limit.
* Nothing new is stored: the saved activation is the one earlier versions already kept for offline use.

**Hardware detection**

* The stages already ran side by side. On the Windows CI machine a detection takes 0.1 to 0.3 seconds before and
  after this change, so the long waits come from parts that machine does not have: a battery, real drives, and
  Windows answering slowly for them. Inside a stage the questions were asked one after the other: three battery
  questions, then the battery report; the drive list, then the system disk, then the health counters.
* Now: these are asked at the same time; the battery report starts beside a slow WMI answer instead of after it
  (the order of preference is unchanged); one WMI connection per namespace is reused and connected while the first
  screen is drawn; the two questions that two stages both asked are asked once.
* The progress box names what has been found (brand and model, processor, memory, drives) and what is still being
  read. No value is shown before Windows reported it, and nothing that could not be read is filled in.
* Each stage's time is in `logs\app.log` (`[Timing]`), also `[Start]` for the start.

**Sending to ITMS**

* Each press of Send made three requests one after the other, each on a new connection: the permission from the
  Hub, the laptop to ITMS, and the outcome to the Hub. "Received" was shown only after the third.
* Now: the connection to the Hub is already open; the permission asked when the window opened counts for 15
  seconds; "Received" is shown when ITMS has answered; the Hub is told in the background (and at the next sync if
  that fails). A second laptop, or a retry, uses the connection to ITMS that is already open.
* Unchanged: the laptop goes directly to the USB's own ITMS website; the request is saved on the USB before it is
  sent; the request id, the retry and the refusal to send to another website.

**Send to ITMS window**: header with the destination and its environment (production is marked differently from
test and staging); the laptop; the destination (USB, ITMS website, environment, connection); one result box. While
sending, each step is ticked when it has really finished. After success: the ITMS request number, the time and the
destination. After a failure: what happened, that the laptop is saved on the USB, and Try again now. Request id and
attempts are under Details.

## ITMS submission permission per USB

Until 2.12.0 a USB could only be activated with an ITMS website. Now the same list has one more choice, **No
permission (not approved for ITMS submission)**, at activation and on the USB's page. Nothing is preselected.

* Hub: a USB with no permission is ACTIVE, has no ITMS website, and is refused the address and key of every
  connection (`/v2/itms/credential` answers 403). Only a Super Admin can change it; the server refuses anyone else.
  USB Management shows the activation status, "ITMS submission" Enabled or Disabled, and the website if there is one.
  No migration: the permission is stored as before 2.12.1 (a USB with a website may send, a USB without may not).
* Laptop Tool: the Send to ITMS button is not shown, and the screen says "ITMS submission is not enabled for this
  USB." The change arrives at the next sync. Laptops that were already waiting on the USB stay there and are not
  sent. Inspection, detection, reports, QR codes, history and sync are unchanged.
* The Laptop Tool part works with the Hub 2.12.0 in production (there: USB's page, ITMS website, "None"). Activating
  a USB without an ITMS website, and the new wording in USB Management, need this version of the Hub.

## QR code

Reported: "the generated QR code is not working in ITMS". The screenshot shows the code read completely by the
scanner, on ITMS's **Lookup Barcode** page. That page searches for a device whose serial number or barcode equals
the scanned text, so it answers "No Matching Device Found". The code carries a whole inspection and belongs on
**Devices → Inspection Queue → Physical Scanner / Camera Scanner**.

Checked with the Laptop Tool's own output (a detection-only code and a saved-inspection code): ITMS's scanner
library (ZXing) reads both pictures back to the identical text, ITMS's decoder accepts both and its intake check
finds them valid. Not checked: a real scanner or camera on a real screen.

Changed in the Laptop Tool: the code is at the top of the window and always whole on the screen (on a 768-pixel
laptop screen part of it was below the fold), the text is below it and says where to scan, and the code is drawn
with a whole number of screen pixels per square instead of being resized. Not changed: what the code contains.
Making Lookup Barcode understand an inspection code would be a change in ITMS, not made here.

## Measurements

Windows CI machine (a virtual machine in a data centre; no battery, no USB stick), same harness before and after.

| What | 2.12.0 | 2.12.1 |
|---|---|---|
| Requests to the Hub before the window opens, activated USB | at least 3, one after the other | 0 |
| Hardware read before the window opens, activated USB | 207 ms (computer and stick) | 55 ms (volume serial and decision) |
| Computer and USB identity, complete | 207 ms | 87 ms |
| USB evidence sent to the Hub | | identical to 2.12.0, 6 fields |
| Hardware detection, first run / later runs | 176 ms / 94 to 109 ms | 159 ms / 78 ms |
| Requests waited for after pressing Send | 3, each on a new connection | 1 (2 when the permission is older than 15 s) |

One request from that machine to the Hub, three runs of six requests each: 760 to 1,120 ms on a new connection
(medians 804, 746, 826); on the open connection either about 300 ms or about 750 ms (medians 742, 352, 745). The
Hub itself answers in under 1 ms; the rest is the way there. So the gain at the start and when sending comes mainly
from the requests that are no longer waited for, and less from keeping the connection open.

The detection times are from a machine without a battery and without real drives, on which detection was never
slow; the three runs were on different CI machines. They show that nothing became slower, not how much faster a
real laptop is.

Not measured: any of this on a real laptop with a USB stick, and a sending to a real ITMS website. The request
times above are from a data centre to the Hub and vary from run to run.

## Tests

* Laptop Tool: 1,396 on Windows CI (14 new), Release build, every screen drawn (the new window in eight states,
  light and dark), the program started on Windows. Hub tests: 325 (2 new for the permission), including direct sending with this
  client code against stand-in ITMS websites: offline and retry, no duplicate, no move to another website, a
  suspended USB.
* Not tested: the real House Test ITMS website, a real USB, a real laptop.
