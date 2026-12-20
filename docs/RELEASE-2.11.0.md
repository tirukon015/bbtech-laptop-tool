# Release 2.11.0: handover in both directions, keyboard layouts per model, who tested what

State on 2026-12-21: published on GitHub. **The Inspection Hub in production still runs 2.10.0**; migration `028` has
not been applied there. Nothing in this release has been run on a real laptop yet: the automated tests simulate the
hardware. The Windows program is an unsigned preview ([CODE-SIGNING.md](CODE-SIGNING.md)).

## Using the 2.11.0 Laptop Tool with a 2.10.0 Hub

Everything that worked in 2.10.0 keeps working. Handovers and issue reports are saved on the USB and shown in the
Laptop Tool at once, but a Hub older than 2.11 refuses these two event types. They wait on the USB, without holding
back other records, and are sent when the Hub is updated.

## Handover

* Each department screen (Hardware, Software, QC, E-Commerce) shows who has the laptop now, **Hand over to** the next
  department, and **Send back or transfer…** to any department. Sending back needs a reason.
* A department that gets a laptop back is open again. Its earlier results are kept; who reopened it, and why, is
  recorded. Every transfer is added to the laptop's history, never replacing an entry.
* **Report issue** records a problem in the laptop's history and sends it to the Hub. ITMS has no endpoint for
  issues, so they stop at the Hub.
* Hub: migration `028` (additive) stores both and lists them in the laptop's timeline. The Hub shows a transfer in
  the history at once, but shows the department as open again only when new work is saved.
* Not included: departments that the Hub defines as a checklist have no handover panel.

## Keyboard test

* The test draws and counts only the keys of the detected model. The catalogue holds 11 model families: Lenovo
  ThinkPad 14" (T480, T490, T14 Gen 1) and 15" with keypad (T580, T590, T15, L15 Gen 1); six Dell Latitude families
  and XPS 13 9310; HP EliteBook 840 G5/G6, 840/845 G7 and ProBook 450 G6. Sources are manufacturer guides and photos
  of genuine parts, not units in hand.
* Any other model gets a generic layout marked "NOT verified". It expects only keys every laptop has; other keys
  appear when pressed and are not counted.
* Click a key to mark it not working; right-click a drawn key that is not on this keyboard.
* A detected layout is not a tested keyboard: the result comes only from the keys pressed.

## Who tested, and USB details

* Test tiles show the employee who saved the result ("Pass (Riyad)"), with a Details window: name, employee id,
  department, time, result and recorded device details.
* The USB port test records the name, manufacturer, model, capacity, vendor/product id and serial of the device as
  Windows reports them. A value Windows does not report stays empty.

## Other changes

* Hardware completes on its six configured tests. WARNING counts as done in the QC gate.
* Main actions show an icon beside their label and a tooltip. The top bar stays; there is no sidebar.

## Tests

Windows CI: Laptop Tool 1,377 of 1,377, Release build, every screen drawn, the program started. Hub 313 of 313.
Not tested: real laptops, keyboards and USB devices; the catalogue layouts against physical units.
