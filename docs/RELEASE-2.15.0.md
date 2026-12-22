# Release 2.15.0 (2026-12-22)

> **Changed in 2.16.0:** the sign-in described below no longer exists. The tester and the person who ships are
> chosen from the employee list, and the `person` route is not called. See [RELEASE-2.16.0.md](RELEASE-2.16.0.md).

Laptop Tool: **Final Testing before delivery**. A laptop that already exists in ITMS is tested one last time,
the existing ITMS laptop is updated (no new request), Final QC approves it in ITMS, and the shipment is recorded.

It needs an ITMS that has the Final Testing routes (ITMS API contract v1, `/api/devices/final-testing/lookup`,
`person`, `submit`, `ship`). With an older ITMS the tool says "This ITMS does not support Final Testing updates
yet" and nothing is changed. The Windows program is **not code-signed** (unsigned preview).

## For staff: the workflow

The four steps are always shown at the top of the screen:

```
1 Final Testing  >  2 Approval  >  3 Ready for Shipment  >  4 Shipped
```

Open it with **Final Testing before delivery** on Home, under TEST, or on the DETECT screen.

### 1. Find the laptop in ITMS

- Type or scan the **ITMS laptop ID** or the **Stock ID** on the label, or press **Find by this computer's
  serial**. A laptop is never searched by its model name.
- The ITMS record is shown: laptop ID, Stock ID, hardware serial on record, name and model, stage, sale and
  delivery, the Final Testing status, earlier rounds, earlier inspections with their QC decisions, and the timeline.
- Tick **This is the laptop on the bench**.

| What the screen says | What it means |
| --- | --- |
| Identity check passed | The hardware serial of this computer is the one ITMS has on record. |
| Confirmation needed | ITMS has no hardware serial on record ("The hardware serial is not on record in ITMS"), or several laptops match, or the serial of this computer could not be read. Type or scan the Stock ID from the label. The Stock ID is not shown on the screen until you have entered it. |
| Stop | ITMS has another hardware serial for this record than this computer, or nothing matches, or the record has no ITMS laptop ID. Nothing can be updated. There is no override. |

### 2. Sign in and test

- **Tester sign-in**: your ITMS login and your personal Laptop Tool code (6 to 12 digits). ITMS records the work
  under your name. The code is kept in memory for this session only: it is not saved on the USB, in a setting, in
  a log or in an export, and it is forgotten when you leave the screen.
- The checklist comes from ITMS. Each item: **Pass**, **Fail**, **Not tested**, and **N/A** only where ITMS allows
  it. Pressing the chosen answer again takes it back. Each item can have a remark.
- Where this tool already has a result for the same thing (keyboard, touchpad, speakers, microphone, camera, Wi-Fi,
  Bluetooth, USB, battery, SSD health, display, Windows activation, physical condition), it is shown under the item
  with **Use this**. Nothing is filled in for you. You decide.
- **Result**: **Passed** is possible only when every item is Pass (or N/A where offered); the screen lists what is
  in the way. **Failed** needs Issues found or Overall remarks, and where the laptop is sent back to (not asked for
  a Sold laptop). **Needs correction** needs remarks.
- Every answer is saved on the USB as you give it. **Save** and **Update Existing Laptop** stay at the bottom.

### 3. Update Existing Laptop

The send window shows the existing laptop and what will be sent, and two choices:

- **Update Existing Laptop**: sends the Final Testing to the laptop ITMS already has.
- **Send as New Request**: shown as not the action for an existing laptop. It is only for a new inspection or a
  laptop that is not in ITMS yet. The link under it opens the ordinary Send to ITMS window for a new laptop.

If ITMS does not answer, the window says "Not confirmed by ITMS yet. Retry is safe." The test stays on the USB and
is sent again exactly as it was, with the same record id, so ITMS cannot record it twice. A test that may have
reached ITMS can no longer be changed. An update that fails never turns into a new request.

### 4. Approval

After a passed test the screen says **Waiting for Final QC approval in ITMS (by a different person)**. Someone
else approves it in ITMS. **Check approval** asks ITMS again and shows its answer and the time it was checked.

### 5. Mark as Shipped

- Possible only when ITMS says the laptop can be shipped. Otherwise the screen shows ITMS's reason.
- The person who ships signs in (**Shipment sign-in**). It may be the tester when ITMS allows that person to ship.
- **Mark as Shipped** asks once, showing the laptop's identity and its current status, then sends the shipment.
- The screen shows **Shipped** only after ITMS confirms. If the sending fails or ITMS does not answer:
  "Not confirmed by ITMS yet. Retry is safe." Trying again sends the same shipment; a second one is never made.
- ITMS never creates a sale here. If the laptop has a sale, its delivery status becomes shipped.
- A round that was tested in ITMS itself, or with another USB, can be shipped too: find the laptop, confirm it,
  **Go to shipment**.

Unfinished work is listed on the first screen under "Saved on this USB, not finished".

## Every test attempt goes to the Inspection Hub

Until now the Hub received the sealed inspection: the last result of each test and one name. From 2.15.0 the tool
also sends every record of the laptop's history, one by one:

- every time a test was run, with its result, the tester named for it (or the signed-in operator), and the time;
- repair notes, the selected test list, handovers, decisions, issue reports;
- a deleted record, as "this attempt was deleted" (the attempt itself stays in the Hub).

For staff nothing changes: tests are run and saved as before. The records are sent by the normal sync, after
everything else. USB & Sync shows "test records sent" and, if the Hub refused one, how many and why. A refused record
is kept on the USB and is not sent again by itself.

- **Earlier records**: when the tool meets a laptop, the records already in its history are sent too, also those
  that came back from the USB's copy after Windows was installed again. A laptop's earlier records are sent when
  that laptop is on the bench again with a registered USB.
- **An older Inspection Hub** does not take test records yet. Then they wait on the USB, the tool asks again an hour
  later, nothing is shown as a fault, and the rest of the sync is not slowed down.
- **Start time**: a test run in a test window now records the moment the window opened. Records made with buttons
  (Windows and Office activation, software installation results), repair notes and decisions have no measured start,
  and neither has any record made before 2.15.0. How a result is decided did not change.
- **Not applicable**: the tool has no "not applicable" result. A test the laptop cannot do is SKIPPED, as before.
- **Unchanged**: sealed inspections and what is sent to ITMS are byte for byte the same (there is a test for it).

The format, with examples, is in [platform/TEST-EVENTS.md](platform/TEST-EVENTS.md). Its first section lists where the
tool sends something else than the first draft of the contract said; the Hub must follow that section, in particular:
a deletion is an event of its own, and "the same event" is decided by `event_id` and `content_sha256`.

## What did not change

- Hardware Testing, Software, QC, the first inspection and its Send to ITMS request are unchanged.
- Sending still needs the same permission: the Inspection Hub says whether this USB may send to ITMS and where,
  and hands over the address and key, which stay in memory. Nothing of a Final Testing goes to the Inspection Hub.
- The Inspection Hub part of this release is described in its own notes.

## For administrators and developers

- Rules and the ITMS client: `src/BBTech.Core/FinalTesting/` (identity rules, checklist rules, the one table from
  checklist keys to this tool's tests, request bodies, client, record store, shipment guard).
- Records: `platform/final-testing/<record id>.json` on the USB, written in one step with the earlier version kept
  as `.bak`. A record holds the laptop's ids, the answers, the tester's name and ITMS person id, what ITMS
  confirmed, and the shipment event. It never holds a personal code, an ITMS address or a key.
- A record belongs to the ITMS website the USB was sending to when it was made and is never sent to another one.
- Before a test is sent for the first time the tool asks ITMS for the laptop again, so the checklist that is sent
  is the one ITMS has at that moment.
- ITMS error codes are turned into plain sentences (wrong code, locked code, not permitted, serial mismatch, not
  approved, already delivered, and so on). HTTP 2xx without `"success": true` is never shown as done.

## Decisions made where the contract left room

- Finding by ID or Stock ID sends only that field; "Find by this computer's serial" sends only the serial.
- An item that was not answered is left out of a Failed or Needs correction test (ITMS accepts that).
- When the tool cannot read a usable hardware serial from the computer, the Stock ID must be confirmed, and
  `hw_serial` is sent as an empty text.
- A shipment is sent with the hardware serial read when the record was made. A record whose test is finished can
  be opened on another computer for sending, the approval check and the shipment only.
- After a sending that ITMS may have received, only the same person can send it again.

## Tests

- `FinalTestingTests` (54 cases): the identity rules, the checklist rules, the request bodies field by field, that
  the personal code is in no file, log line or text form, the same record id and event id on every retry, no second
  shipment event on a second click or while a sending is on its way, every refusal and failure against a stand-in
  ITMS, the record store, and the answers a real ITMS gave (`tests/fixtures/final-testing`, ids and names replaced).
- `TestEventTests` (25 cases): every field of a test record, the tester source, statuses never changed, unknown
  values left empty, the queue on the USB (sending again after a failure, partial acceptance, a conflict kept with
  its reason, a Hub without the route), earlier records sent once only, and sealed inspections and the ITMS request
  unchanged. The examples in `tests/fixtures/test-events` are what the tests compare against.
- The whole solution and the screen check program compile in Release on Linux.

## What was and was not checked

Stated plainly: **the screens of this release were written and compiled on Linux and have not been opened on
Windows yet.**

- **Checked against a real ITMS (the test website, Host STG) on 2026-12-22**, with the tool's own client, rules,
  workflow and record store (`tests/BBTech.FinalTesting.StgCheck`), 45 checks, all passed: finding a laptop by Stock
  ID, hardware serial and laptop ID; sign-in right and wrong; the identity rules on the real record (same serial,
  other serial stops, no serial on record needs the Stock ID); a failed mandatory item blocks Passed in the tool and
  in ITMS; submit, then "waiting for Final QC"; sending the same record again makes no second round; shipping before
  approval is refused with the right sentence; after approval the laptop can be shipped; a person without the
  Shipment permission is refused; shipped; a second Mark as Shipped answers the first shipment; an unknown laptop; a
  wrong key; an unreachable address. The test laptops, roles and codes were removed again and the row counts of the
  test website were the same as before.
- That run found no fault in the client. One field ITMS sends was not read (`shipment_status`); it is read now.
- Checked on Linux: the rules, the ITMS client and the test records by unit tests; that every new screen compiles.
- Added to the Windows screen check (`tests/BBTech.LaptopTool.RenderCheck`), which CI runs on Windows: every state
  of the new Final Testing screens from made-up ITMS answers. It had **not** been run when these notes were written.
  Until it has, layout faults are possible.
- Not checked anywhere yet: the screens on Windows, a sign-in typed by a person, scanning a Stock ID label, a
  physical laptop, a Sold laptop through the tool's client, and the upload of test records to a real Inspection Hub
  (the Hub's side was being built at the same time; the tool was tested against a stand-in and the shared examples).
