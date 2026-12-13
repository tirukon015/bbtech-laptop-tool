# Touchpad testing (2.3.0)

Used by the Hardware and the Software / QC touchpad tests; both open the same panel.

| Part | Where |
|---|---|
| Rules: which device is the touchpad, which checks it supports, what counts, which result is allowed | `src/BBTech.Core/Touchpad` (no Windows code, unit tested) |
| Windows input: raw input, HID report parsing, device ids from WMI | `src/BBTech.LaptopTool/Touchpad` |
| Screen | `src/BBTech.LaptopTool/UI/Tests/TouchpadTestPanel.cs` |

> **Not yet verified on hardware.** The rules are unit tested with simulated devices and reports. The Windows part compiles,
> but it has not been run on Windows or on any touchpad. Use the checklist at the end before relying on it.

## Which device was used

Every mouse message carries the handle of its device (Windows raw input). Only messages from the touchpad count, so an
external mouse cannot complete a check; the screen says so when a mouse is used. Some messages carry no device, because a
driver or Windows made them from finger movements. They count only when:

- the touchpad reported a finger just before (movement 150 ms, click 400 ms, scroll 1200 ms because of inertia), or
- it is a wheel message and the touchpad is a Synaptics, ELAN or ALPS one with its own driver.

Anything else is shown as "not counted". Input is read only while the test window is in front, and the previous
registration is restored when it closes.

## What each kind of touchpad supports

| Touchpad | How it is recognised | Required for PASS | Optional | Not possible |
|---|---|---|---|---|
| Precision Touchpad (I2C or USB) | HID touchpad collection (usage 0x0D / 0x05) | Movement, line, left, right, double click, two-finger scroll, two fingers, whole surface | Pinch and swipe | – |
| Synaptics, ELAN, ALPS, FocalTech with its own driver | Vendor id, driver service or the Windows name | Movement, line, left, right, double click | Scroll | Two fingers, surface, pinch |
| PS/2 device in a laptop without a vendor id | PS/2 connection and a laptop chassis | as above | Scroll | as above |
| External touchpad | Bluetooth or USB touchpad | as its own kind | | |
| None reported | – | Nothing: PASS, WARNING and FAIL are blocked | | all |

"Not supported" is a limit of the driver and is never a failure. When Windows reports no touchpad, record **COULD NOT CHECK**
or **SKIP**. Only when the technician confirms "This laptop has a touchpad" may **FAIL** be recorded.

Limits: a PS/2 pointing stick and a PS/2 touchpad can look the same. A touchpad switched off in the BIOS or by a function
key is not visible at all. A touchpad connected by USB can be built in or external.

## The checks and their limits

| Check | Done when | Why this value |
|---|---|---|
| Movement | The pointer reached all four corner marks | |
| Follow the line | End reached, no jumps, 85 % of the positions within 24 px of the line | The 48 px lane (about 12 mm at 100 %) is wide enough for an untrained hand. A jump is more than 200 px within 50 ms, about five times the speed of a hand following a line |
| Left, right, double click | Received on the box; double click by Windows' own time setting | |
| Two-finger scroll | Windows scrolled both ways, or both directions were recognised from the fingers | Scrolling can be switched off in Windows; the note says which of the two was seen |
| Two fingers at once | Two fingers for 300 ms | |
| Whole surface | Every inner field (50 of 84) reported a finger | The outer ring is shown only: palm rejection and rounded corners hide parts of it on good pads |
| Pinch and swipe | One recognised | Optional, because users switch it off |

An attempt outside the line's limits is not a failure: it stays in the history and the check is repeated. Only the
technician can say **Does not work**. The time between reports is measured and stored, with no pass limit: it includes
Windows' and the app's own delay.

## Physical checklist (to be done on real laptops)

Record model, Windows version and driver for each.

- [ ] Precision Touchpad over I2C (ELAN, Synaptics, Goodix or similar): all nine checks; finger picture follows the fingers
- [ ] Precision Touchpad: number of fields that cannot be reached on a good pad; inner fields must all be reachable
- [ ] Synaptics with its own driver; ELAN with its own driver; ALPS: movement and clicks count, scroll counts
- [ ] PS/2 touchpad with the Microsoft driver
- [ ] External mouse connected: none of its movements, clicks or wheel turns count; the hint is shown
- [ ] Mouse and touchpad used at the same time
- [ ] Tap, press, two-finger tap and corner press are all received; tapping switched off in Windows
- [ ] Scrolling switched off in Windows; natural (reversed) scrolling
- [ ] Touchpad switched off by function key or in the BIOS; desktop PC without touchpad
- [ ] Mouse or USB touchpad plugged in and removed while the test is open
- [ ] Remote desktop session (nothing may count as touchpad)
- [ ] 100 %, 125 %, 150 % and 200 % scaling; 1366×768; light and dark theme
- [ ] During "Whole surface" no button is pressed by accident; Esc releases the pointer
- [ ] After the test, a mouse and the touchpad work normally in other programs
