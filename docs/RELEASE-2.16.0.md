# Release 2.16.0 (2026-12-23)

Laptop Tool: **Final Testing by employee name**. Nobody signs in to ITMS on the bench any more, a laptop that is not
marked as Sold yet can be asked for from the tool, and the normal tests can be run inside Final Testing.

It needs an ITMS that has the Final Testing update for employee names (its lookup answer names the features
`named_tester` and `sold_request`). With an ITMS that does not, the tool says "This ITMS website does not have the
Final Testing update for employee names yet. Ask the administrator to update ITMS." and starts and sends nothing.
The Windows program is **not code-signed** (unsigned preview).

## For staff: what is different

### 1. No sign-in

The ITMS login and the personal Laptop Tool code of 2.15 are gone. Nothing on the Final Testing screens asks for
them. The tester and the person who ships are chosen from the employee list of the Inspection Hub, the same list
and the same window as at Finish Inspection.

- After **Start Final Testing** the tool asks **Who does the Final Testing?** Choose your name and press
  **Set as tester**. The screen then shows **TESTER: your name (your departments)**. **Change tester** is there
  until the test has been sent.
- At **Mark as Shipped** the tool asks **Who ships this laptop?** in the same way, or you press
  **Same person as the tester**.

### 2. Final Testing is the E-Commerce team's work

- An employee whose departments include **E-Commerce** only chooses their name.
- Anyone else must confirm: a window **Confirm your name** says "NAME is not in the E-Commerce team" and asks for
  **Your full name**. **Confirm** works only when what was typed is the chosen name (capital letters and spaces
  before or after it do not matter). Without it nothing is sent. There is no PIN and no code.
- The same rule holds for the tester, for the person who ships and for the person who asks for Mark as Sold.
- ITMS records the name, and that the employee was outside the E-Commerce team.

### 3. Request Mark as Sold in ITMS

Final Testing starts when a laptop is marked as Sold in ITMS. Either way works now:

- Somebody marks it as Sold in ITMS, and the tool lets the test start; or
- on the bench, when the screen says **This laptop cannot be tested at its stage in ITMS**, press
  **Request Mark as Sold in ITMS**. The tool asks **Who asks for Mark as Sold?**, sends the request, and when ITMS
  has confirmed it Final Testing starts at once. The request does not mark the laptop as Sold by itself: the people
  in ITMS see the request and press Mark as Sold there.
- When a request is already open, the screen shows **Mark as Sold was requested by NAME on DATE** and the test can
  be done.
- If ITMS did not answer, the screen says so and offers **Send the request again**. Sending again is safe: it is
  the same request, never a second one.

### 4. The normal tests inside Final Testing

The test step has a **Tests** card with the tool's usual test screens: Display, Keyboard, Touchpad, Speaker,
Microphone, Camera, Wi-Fi, Bluetooth, USB ports, Battery, Storage, Physical inspection, Screen colour, RAM and
Headphone. Each checklist item that has a test also has **Run test: ...** beside it.

- A test opens the same window as in a normal inspection and is saved in the laptop's history in the same way.
- When the test belongs to a checklist item, its result fills in that item: Pass when every part of the item
  passed, Fail when a part failed. A warning or a skipped test fills in nothing. **You can still change the answer.**
- Items no test stands for (for example packaging, identity, Windows activation, charger) keep Pass, Fail and
  Not tested as before.
- Results recorded before this Final Testing started are shown under the item as "Recorded earlier by this tool"
  with **Use this**; they are never filled in by themselves.
- Every result of a test run inside the Final Testing is sent to ITMS with it, and each attempt goes to the
  Inspection Hub as before.

## For administrators

- Nothing is to be set up per person in ITMS for the Laptop Tool: no login, no personal code. The employee list and
  the departments come from the Inspection Hub. An employee is in the E-Commerce team when one of their departments
  is named E-Commerce in the Hub (capital letters, the hyphen and spaces do not matter).
- The tool sends the employee's ID and name, the names of their departments, and the typed name of an employee
  outside the E-Commerce team. It sends no role (the Hub's list has none).
- New refusals of ITMS are said plainly: no employee named, the typed name missing, and a Mark as Sold request ITMS
  does not take for the laptop.
- A record saved on a USB by 2.15 still opens. If it was sent but never confirmed, it is sent again with the same
  record id under the name of the employee chosen now.

## Technical notes

- Requests: `submit.tester`, `ship.operator` and `sold-request.requested_by` are one "person" object:
  `employee_id`, `name`, `role` (always empty), `departments`, `ecommerce`, `confirmed_name`.
  `POST /api/devices/final-testing/sold-request` carries an `event_id` that is made once and kept in the record on
  the USB. The `person` route is no longer called.
- Every Update Existing Laptop and every shipment asks ITMS for the laptop first, so an ITMS without the update is
  noticed before anything is sent.
- Tests run from the Final Testing screen are recorded as General Testing results (they never count for, or
  disturb, a department's inspection) and name the tester of the Final Testing. The department session that was
  open is put back after each test.
- The record on the USB (`platform/final-testing/<id>.json`) now also holds the tester and the person who shipped
  as employees, the Mark as Sold request, and which answers a test filled in. It never holds an ITMS address or key.
- The Inspection Hub (`server/`) is unchanged.

## What was checked, and what was not

- Unit tests (`tests/BBTech.Core.Tests`), run on Linux under mono: 1613 tests, 1603 passed, 10 failed. The 10 are
  tests outside Final Testing that pass only on Windows. All Final Testing tests passed, among them: the person
  object, the E-Commerce rule, the typed name, the features check, the Mark as Sold request including sending it
  again with the same id, the submit and ship bodies without login or code, a 2.15 record that still opens, and the
  filling in of checklist items by tests.
- The Windows program, the screen check and the staging check program compile. The continuous integration run on
  Windows runs all unit tests and draws the screens, including the new ones.
- **Not checked:** nobody has opened the new screens on a Windows computer or used them on a physical laptop. In
  particular, running a test from the Final Testing screen (the test window, the saving of its result, the session
  that is put back afterwards) was not run anywhere; it compiles and its rules are unit-tested, no more.
- **Not checked:** this build was not run against a live ITMS. The requests were written from the agreed contract
  and tested against stand-in answers. The staging check program was changed to compile and was not run.
