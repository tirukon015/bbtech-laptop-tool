# Release 2.13.0 (2026-12-21)

Laptop Tool: the coloured design of release 2.2.0 is back on the test screens, the touchpad test is the simple one
again, and QC chooses the sales channel (FC or SHP) at the top of the QC screen. The Inspection Hub program is
unchanged from 2.12.2.

## Which design was restored

The history was compared before anything was changed:

| Version | Date | Look |
| --- | --- | --- |
| First version (commit `f5918b4`) | 2026-10-04 | Plain lists. Not the target. |
| 2.1.0 to 2.2.0 (commits `c5e72ad`, `7cfa847`, `42132e9`) | 2026-12-05 to 2026-12-06 | Card grid, one colour per test icon, soft coloured status pills, tinted department steps, tinted QC banner. **This is the reference.** |
| 2.3.0 and later (commits `6b9d301`, `6f6428e`, `020adb9`) | 2026-12-13 | Everything made grey and flat. |

What came back, taken from the 2.2.0 code (same colours, sizes and corner radii):

- **Test tiles on Hardware, Software and QC**: every test has its own icon colour again (Keyboard blue, Touchpad
  violet, Display cyan, Screen colour pink, Battery green, Storage amber, Camera teal, Microphone purple, Speaker
  orange, Wi-Fi sky blue, USB slate, RAM indigo, Headphone dark orange, Bluetooth blue, and so on), with a white
  icon. The result is a soft coloured pill: green passed, red failed, amber warning, grey not tested.
- **Inspection header**: the status is a coloured badge, and Hardware, Software, QC and E-Commerce are four tinted
  steps (green completed, red failed, amber in progress, grey pending), each with its icon in a bordered tile.
- **QC readiness card**: tinted green, amber or red with a border in the same colour.

Two things are different from 2.2.0, on purpose:

- In 2.2.0 only the Hardware screen had coloured icons; Software and QC icons were grey. Now all three screens have
  them. A check that exists on several screens has the same colour everywhere.
- Text colours stay the darker ones introduced in 2.3.0, because they pass the contrast tests in both themes.

There was never a progress bar control in any version: the row of four department steps is the progress display,
and it is the one that was restored.

## Touchpad test

- The touchpad test every department opens is the simple one of 2.2.0: move over the grid, then left click, right
  click, double-tap and scroll.
- The step-by-step test that replaced it in 2.3.0 is kept as **Advanced Mouse Testing (optional)**, a button in the
  touchpad test. It opens in its own window with one button, **Back to the touchpad test**.
- Advanced testing records no result of its own. What was done there is added as a note to the touchpad result.
  Opening it and going back changes nothing. A check that was not done there is never recorded as failed, and no
  result is refused because advanced testing was left out.

## Sales channel (FC / SHP)

- **FC: Facebook & Carousel** and **SHP: Shopee** are two buttons in the header of the QC screen, beside the
  inspection number and status. The chosen one is filled with its colour. While nothing is chosen an amber badge
  says **Sales channel: not selected**.
- The same badge is beside the QC FAIL and QC PASS buttons, which stay on screen while the checklist scrolls, and
  in the header of the Hardware, Software and E-Commerce screens (read only there).
- The program never chooses a channel. QC PASS asks for it when none is chosen. After QC PASS it cannot be changed
  in the Laptop Tool (a correction is made in ITMS, or with Save as new inspection).
- Each choice is one record in the laptop's history; a change adds a record and keeps the earlier one. It is not a
  test and does not count in any checklist. A new inspection starts without a channel.
- Only QC can choose it, and not in General Testing.

## ITMS

The request to ITMS carries the channel as `fc_shp` (`"FC"` or `"SHP"`), in the QR Code and in Send to ITMS, and
in the traceability record (`qc.sales_channel`). When QC has not chosen one the field is left out and the request
is the same as before. Request ids, the request format, retries and the history are unchanged.

No change to ITMS or to the Inspection Hub is needed. ITMS has read `fc_shp` from the request since 2026-11-27:
the reviewer's registration form opens with that channel selected, and from there it follows the laptop through
Inventory, E-commerce, Final Inspection, Final QC and Delivery. Checked on Host STG on 2026-12-21 with requests
built by this version: with `SHP` the form opened with "SHP: Shopee" selected, without a channel it showed
"Select...", and sending the same request again was answered "already received".

## Also fixed

- Final check before delivery: the hardware recheck is started once per screen. Before, a recheck that could save
  nothing was started again by the refresh it caused.

## Text

No long dashes in new or changed text. The skipped mark on the test tiles is a short hyphen.

## Tests

- Unit tests on Windows: 1,420 passed, 0 failed (24 new in `SalesChannelTests`).
- Screen check on Windows, light and dark: the QC screen with no channel, FC, SHP and after QC PASS, at 1366 x 768
  (125 %) and in a narrow window; Hardware, Software and E-Commerce with sample results; the touchpad test and
  Advanced Mouse Testing. The check also proves on the real controls that the touchpad test refuses no result and
  that an advanced window that was only opened notes nothing.
