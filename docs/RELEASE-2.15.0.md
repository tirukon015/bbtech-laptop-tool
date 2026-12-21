# Release 2.15.0 (2026-12-22)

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

- New unit tests (`FinalTestingTests`, 47 cases): the identity rules, the checklist rules, the request bodies
  field by field, that the personal code is in no file, log line or text form, the same record id and event id on
  every retry, no second shipment event on a second click or while a sending is on its way, every refusal and
  failure against a stand-in ITMS (already recorded, serial mismatch, not permitted, not approved, wrong code,
  locked code, server error, no connection, time-out, unreadable answers, an older ITMS), and the record store.
- The whole solution and the screen check program compile in Release on Linux.

## What was and was not checked on real Windows

Stated plainly: **the screens of this release were written and compiled on Linux and have not been opened on
Windows yet.**

- Checked on Linux: the rules and the ITMS client by unit tests; that every new screen compiles.
- Added to the Windows screen check (`tests/BBTech.LaptopTool.RenderCheck`), which CI runs on Windows: every state
  of the new screens from made-up ITMS answers (find, confirm, serial mismatch, no serial on record, several
  matches, no match, the checklist empty and in progress, waiting for approval, ready for shipment, shipment not
  confirmed, shipped, both sign-in windows, the Update Existing Laptop window). It had **not** been run when these
  notes were written. Until it has, layout faults are possible.
- Not checked anywhere yet: a real ITMS with the Final Testing routes, a real sign-in with a personal code, a real
  shipment, scanning a Stock ID label, and a physical laptop.
