# BBTech Laptop Tool and Inspection Hub 2.7.0

## What changed

| Part | Change |
|---|---|
| USB groups | New page **USB Management › Groups**. A group is a named set of USBs that can share one ITMS profile |
| Employee performance | A trend line and pass rate per employee; passed, failed and incomplete per day on each employee's page |
| Dialogs | A confirmation opens as a dialog of the page instead of the browser's question |
| Messages | The result of an action floats above the page; good news leaves after 7 seconds, a refusal stays |
| Motion | Short transitions between pages and on cards; none when the device asks for reduced motion |
| Browsers | Checked in Chromium, Firefox and WebKit (Safari's engine) |
| Laptop Tool | No change in behaviour; rebuilt as 2.7.0 so both parts carry one version |
| Database | Migration `022_usb_groups.sql`: one new table and one new column. No existing row changes |

## USB groups in short

1. **USB Management › Groups › Create a group.** Give it a name.
2. On the group's page, **Add a USB**. A USB is in one group at most; adding it moves it.
3. A Super Admin may choose the group's **ITMS profile**. Each USB without a profile of its own then sends there
   from its next sync. A USB with its own profile keeps it.
4. A group grants no permission. Each USB still needs **Allow direct ITMS submission** on its own page.
5. An empty group can be archived. Nothing is deleted.

## What did not change

Every page address, every form, the `/v2` API, the QC rules, the USB lifecycle and all stored data. Without scripts
every action still works: the browser asks the confirmation question and the result is a notice in the page.

Hub 2.6.0 runs on the 2.7.0 database (it ignores the new table and column), so going back is one switch of the
release folder and no database step.

## Checked

| Check | Result |
|---|---|
| Hub tests (PostgreSQL 18) | 250 passed, 0 failed |
| Laptop Tool tests on Windows (GitHub) | see BUILD-INFO in the release folder |
| Migration 022 on a fresh copy of production | applied; inspections and USB rows identical before and after |
| Every page, signed in, at 1366 and 390 px, in Chromium 131, Firefox 132, WebKit 18.2 | all opened; no script errors; no sideways scrolling |
| Group workflow in each of the three browsers | create, add a USB, cancel in the dialog, Escape, confirm, archive: all as expected |

## Not checked

1. A real laptop: hardware readings, SSD health and the test windows need a physical machine.
2. A real ITMS or cloud system: no address or credential has been entered.
3. Safari on a Mac or iPhone itself. WebKit on Linux is the same engine but not the same program.
4. The with-tools EXE started on Windows.

## Known limits

1. Sidebar counts and messages are read when a page opens; they do not update while a page stays open.
2. A group carries an ITMS profile only. Status changes, permission to send and credentials stay per USB on purpose.
3. The limits of [RELEASE-2.5.0.md](RELEASE-2.5.0.md) still hold.
