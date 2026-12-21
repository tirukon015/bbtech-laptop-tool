# Release 2.13.0 (2026-12-21)

Laptop Tool: the coloured design of release 2.2.0 is back on the test screens, the touchpad test is the simple one
again, and QC chooses the sales channel (FC or SHP) at the top of the QC screen. Memory slots, speeds and the drive
interface are detected, shown and sent to ITMS again. The Inspection Hub program is unchanged from 2.12.2.

The Windows program is **not code-signed** (unsigned preview): Windows SmartScreen will warn when it is started.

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

The channel needs no change in ITMS or in the Inspection Hub. ITMS has read `fc_shp` from the request since 2026-11-27:
the reviewer's registration form opens with that channel selected, and from there it follows the laptop through
Inventory, E-commerce, Final Inspection, Final QC and Delivery. Checked on Host STG on 2026-12-21 with requests
built by this version: with `SHP` the form opened with "SHP: Shopee" selected, without a channel it showed
"Select...", and sending the same request again was answered "already received".

## Hardware details: memory slots, speeds and drive interface

### What was missing, and why

- **Memory slots and speeds, drive maker and interface were no longer sent to ITMS.** Since commit `112ff6c`
  (2026-12-15, version 2.12.0) Send to ITMS goes directly from the laptop to ITMS. That request was built without
  the traceability part, which was the only place that carried slot counts, the rated and the configured memory
  speed, and the drive's maker and interface. The earlier ways (through `ItmsTransmissionService`, then through
  the Hub) had carried them.
- **The QR Code never carried memory modules at all.** The request built from the saved inspection
  (`ItmsPayloadBuilder`, commit `f0a1d6c`) sent memory only as the text "16GB DDR4", and the smaller QR Codes kept
  one drive without its type or interface.
- **The DETECT screen had no slot count** (only the Technical record had one), and the detection model had no
  field for slots, drive maker or a corrected interface.
- **Drive interface**: an NVMe drive behind a RAID controller (Intel RST) was reported as "RAID", and the storage
  summary was not updated when the health step found out that a drive is an NVMe SSD.

### What is detected now

| | Source in Windows | When it is not reported |
| --- | --- | --- |
| Total memory, each module's size, slot name, maker, part number | `Win32_PhysicalMemory` | Not reported |
| Generation (DDR3, DDR4, DDR5, LPDDR...) | SMBIOS memory type, older type number as fallback | Not reported (never a default) |
| Rated speed and configured (operating) speed | `Speed` and `ConfiguredClockSpeed`, kept apart | Not reported |
| Slots: total, used, empty | `Win32_PhysicalMemoryArray`, system memory arrays only | Total and empty: Not reported. A total smaller than the fitted modules is not shown. |
| Drive size, model, serial, firmware, SSD or HDD, health | Windows storage service, SMART / NVMe health | Not reported |
| Drive interface (NVMe, SATA, ATA, USB, RAID...) | Bus type, plus the drive's device id for NVMe behind RAID or SCSI | Not reported |
| Drive kind | SSD or HDD together with the interface: NVMe SSD, SATA SSD, SATA HDD, SSD, HDD | Not reported. An SSD is called NVMe only when its interface is NVMe. |
| Drive maker | Windows, else the maker a well-known model name starts with | Not reported |
| Drives inside the laptop | Count without external USB drives | |

Detection is as fast as before: the slot count is one extra short question (3 second limit) and the drive device
ids are asked while the drive list is read.

### What is shown

DETECT, More details:

```
RAM                24 GB
Memory modules     16 GB + 8 GB
Generation         DDR4
Speed              3200 MHz
Slots used         2 of 2
Empty slots        0
Module 1 (DIMM 1)  16 GB, DDR4, 3200 MHz
Storage device 1   512 GB SSD (Windows disk)
Interface          NVMe
Type               NVMe SSD
Manufacturer       Samsung
Model              ...
```

When the rated and the configured speed differ both are named, for example "2667 MHz (rated 3200 MHz)".

### What is sent to ITMS (added keys only; nothing was renamed or removed)

- `memory_details`: `total_slots`, `populated_slots`, `empty_slots`, `type`, `speed_mhz`, and per module
  `rated_speed_mhz`, `configured_speed_mhz` next to the existing `capacity_bytes`, `speed_mhz`, `type`, `slot`,
  `manufacturer`, `part_number`. `total_slots` and `empty_slots` are left out when the laptop does not report them.
- `storage_devices[]`: `interface`, `storage_type`, `manufacturer`, `firmware_version` next to the existing keys.
- `storage_device_count`: drives inside the laptop.
- The same in Send to ITMS, in the request built from a saved inspection and in the QR Code. The smaller QR Codes
  keep the memory summary and what every drive is, and drop makers, part numbers and serials first.
- Request ids, the USB permission, retries and the stage display are unchanged. The Hub still does not carry the
  inspection: the laptop sends it to ITMS itself.

## QC screen refinement

After the first 2.13.0 pictures the QC screen was made calmer, keeping the colours:

- One icon set (the Windows icon font) for every mark. Typed check marks and crosses are gone; a status is a small
  glyph and a word.
- The four department steps have no boxed icon tile any more: a tinted row with a coloured edge, the name, the
  state, and who did it and when.
- History, Technical record and Save as new inspection share one quiet link style.
- Handover: **Hand over to (next department)**, **Send back or transfer** and **Report issue** are one row of
  compact buttons; the first is the filled one. In a narrow window the row moves under the text.
- The readiness line reads "Hardware ready, Software ready, QC checklist 5 of 12, 1 problem".
- Light and dark use the same layout; only the colours differ.

## Also fixed

- Final check before delivery: the hardware recheck is started once per screen. Before, a recheck that could save
  nothing was started again by the refresh it caused.

## Text

No long dashes in new or changed text. The skipped mark on the test tiles is a short hyphen.

## Tests

- Unit tests on Windows: 1,472 passed, 0 failed (24 new in `SalesChannelTests`, 52 new in `HardwareFactsTests`:
  several modules, DDR generations, rated and configured speeds, used and empty slots, slot total not reported,
  NVMe SSD, SATA SSD, SATA HDD, NVMe behind a RAID controller, several drives, unknown values, the request to ITMS
  and the QR Code).
- Hardware detection on real hardware: the new detection ran on the Windows build machine, which is a virtual
  machine. It reported 2 of 2 slots, two modules without generation or speed (shown as Not reported) and two NVMe
  SSDs. It was **not** run on a physical laptop for this release; the rules for physical memory and SATA drives are
  proven with made-up values only.
- ITMS on Host STG, with requests built by this version: the Inspection Queue, the review window, the registration
  form and the inventory page showed modules, generation, both speeds, slots and every drive's interface; a request
  without those values showed "Not reported".
- Screen check on Windows, light and dark: the QC screen with no channel, FC, SHP and after QC PASS, at 1366 x 768
  (125 %) and in a narrow window; Hardware, Software and E-Commerce with sample results; the touchpad test and
  Advanced Mouse Testing. The check also proves on the real controls that the touchpad test refuses no result and
  that an advanced window that was only opened notes nothing.
