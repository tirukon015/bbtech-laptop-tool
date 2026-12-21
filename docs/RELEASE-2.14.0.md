# Release 2.14.0 (2026-12-22)

Laptop Tool: the BBTech blue top bar is back, the inspection overview is minimal and opens on request, and the
speaker and headphone tests always have test media. The Inspection Hub program is unchanged from 2.12.2.

The Windows program is **not code-signed** (unsigned preview): Windows SmartScreen will warn when it is started.

## The BBTech look: two historical references combined

| Reference | Commit | What was taken from it |
| --- | --- | --- |
| The first BBTech interface (2026-10-04) | `f5918b4` | The blue top bar: a gradient from navy `#061E63` through royal blue `#0B3FCB` to light blue `#0A86D6`, the colours of the logo, with white text. It was replaced by a plain white bar in `c5e72ad`. |
| The colourful version (2.1.0 to 2.2.0, 2026-12-05/06) | `c5e72ad`, `7cfa847`, `42132e9` | One colour per test icon, soft status pills, tinted department steps. Restored in 2.13.0 and kept. |

- The top bar of every screen is the blue gradient again. Back, the status line and More are white outlined
  buttons on it. The status mark keeps its meaning with a light tint (green, amber, red).
- The dark theme uses the same three blues one step deeper. It is the same design, not a different one.
- Nothing else got a gradient. Cards, lists and the test screens are unchanged from 2.13.0.

## Minimal inspection overview

The card at the top of the Hardware, Software, QC and E-Commerce screens is one line by default:

```
Inspection 1  [Latest]  [In progress]  Now with QC                                   [Details v]
SALES CHANNEL  [FC: Facebook & Carousel]  [SHP: Shopee]
```

- Above it, as before, the one-line laptop strip shows the model and the serial number.
- **Details** opens the rest: the four department steps with who and when, who has the laptop, **Hand over**,
  **Send back or transfer**, **Report issue** in one row, and History, Technical record and Save as new inspection.
  **Less** closes it again.
- The choice is remembered on the USB and is the same on every department screen and after a restart.
- Opening and closing only changes what is shown. No result, note or selection is touched.
- Problems are never folded away: "Hardware changed after QC PASS" and "Returned by QC" show in both views.
- The Hardware Tests list, Required / All tests, the selected count, Add tests and the overall result are unchanged.

## "BBTech test media is unavailable": cause and fix

**Cause.** The speaker and headphone tests play a video clip that is packed into the program at build time. The
public download is built without it: the origin and the licence of that clip are not known
(`build/third-party-components.json`: "Unknown source", not for public distribution), so it cannot be published.
Every published program since 2.12.0 therefore said "BBTech test media is unavailable." It was not a fault of the
laptop's speakers, drivers or Windows.

**Fix.** The program now makes its own test media: the **BBTech speaker test sequence** (33 seconds of sine tones,
nothing recorded): left only, right only, both, a low, a middle and a high tone, and a rising tone for rattles and
distortion. The window says which part is playing ("Now playing: Left speaker only"). Play, Pause, Stop, volume and
progress work as before, and the test notes record how far it was played.

- A program built with the clip still plays the clip.
- If Windows' media player parts refuse the file (for example a Windows N edition without the Media Feature Pack),
  the sequence is played with the basic Windows sound player instead.
- If it still cannot be played, the message says why (no sound output device, the temporary folder cannot be
  written, or the reason Windows gave) instead of only "unavailable".
- Finishing the sequence never marks the test as passed. The employee decides.

Camera and microphone tests were not changed. They were read through for this release: both already say whether
no device was found, access is denied in Windows privacy settings, or the device is in use.

## Unchanged from 2.13.0

Hardware details (memory modules, generation, rated and configured speed, slots; drive interface, kind, maker),
the sales channel (FC: Facebook & Carousel, SHP: Shopee), the simple touchpad test with optional Advanced Mouse
Testing, direct Send to ITMS with the USB's permission, and the one-time USB activation with a background check.

## Text

No long dashes in new or changed text.

## Tests

See the release page for the counts of the Windows build that produced the download.

- New unit tests: `SpeakerTestSequenceTests` (the file is a complete stereo WAV, a left-only part is silent on the
  right and the other way round, no clipping, the part names follow the time).
- Screen check on Windows, light and dark: QC with the overview minimal and opened, in a narrow window, and every
  test window including Speaker and Headphone.
- Sound was **not** listened to on a physical laptop for this release: the build machine has no speakers. The
  sequence is proven by its samples, and the window by the screen check.
