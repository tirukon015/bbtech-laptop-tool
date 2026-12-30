# Windows Laptop Tool 2.18.2 and BBTECH DIAG 1.0.0

**Same** = same rule or value. **Mac** = done the way macOS allows. **No** = not in DIAG 1.0.0. **N/A** = does not exist on a Mac.

## Device information

| Information | Windows | DIAG on a Mac |
|---|---|---|
| Brand, model, identifier, serial number, UUID | Yes | Same |
| Mainboard serial number | Yes | Not available: macOS does not give it to programs |
| Processor, cores, threads | Yes | Same, plus performance and efficiency cores. Clock speed on Intel only |
| Memory total and modules | Yes | Total always; modules on Macs that have them |
| Drives, size, firmware, serial number | Yes | Same |
| Drive health (NVMe and SATA SMART) | Yes, CrystalDiskInfo too | Same rules, read through Apple's interfaces. Not yet confirmed on a physical Mac |
| Battery health, cycles, charge | Yes, mWh | Yes, mAh. The mWh fields stay empty instead of being estimated; the mAh values are in `battery_details.source` and the evidence record |
| Graphics, displays, camera, sound, Wi-Fi, Bluetooth, Ethernet, USB | Yes | Same |
| Touch screen, pen, TPM, BIOS date, product key | Yes | N/A |
| Activation Lock, FileVault, startup security | N/A | Mac |

## Tests

| Test (`test_id`) | Windows | DIAG |
|---|---|---|
| Display, ScreenColour, Keyboard, Touchpad, Mouse, Speaker, Headphone, Microphone, Camera | Yes | Same ids, in the browser |
| Battery, Storage | Yes | Same ids and limits (battery 80 % and 60 %). A pass needs a measurement |
| Ram | Manual | Writes and verifies up to 2 GB. Not a complete memory test, and the result says so |
| WiFi, Bluetooth, Usb, PhysicalInspection | Yes | Wi-Fi measured; the others are confirmed by the inspector |
| Charging, power and startup, processor load, thermal, storage speed, external display | As added tests | Sent as `Custom:...`, as the Windows tool names added tests |

Mac mini, Mac Studio, Mac Pro and iMac have no battery, charging or trackpad test: these are **Not applicable**, never failed. A Mac mini's separate
screen and keyboard are optional. A laptop whose battery is missing keeps the test.

## Results sent to ITMS

| DIAG | ITMS receives |
|---|---|
| Pass, Warning, Fail, Not tested | the same word |
| Not available | `COULD NOT CHECK` |
| Needs manual check | `NOT TESTED`, with "Manual verification required." in the notes |
| Not applicable | not in `tests`; named in `field_qualities` as `UNSUPPORTED` with the reason |

The overall result follows the Windows rule: any failure is FAIL; every required and recorded test passed or with a warning is PASS; otherwise
INCOMPLETE. There is no grade formula in the Windows tool, so DIAG has none: the inspector chooses Grade A, B or C.

The request has the same keys, in the same order, as the Windows program's own code writes (`contract/windows-reference-payload.json`), plus the
evidence record `bbtech_traceability`, which the contract already defines. Defects, service records and remarks are in `condition.notes`. Photos have no place in
the contract: they stay on the inspected computer and in the printed report.

**One difference to know:** the Windows program today sends only the detected hardware ("DETECTED"). DIAG also sends tests, condition and inspector,
which the contract allows and ITMS accepts.

## Other functions

| Function | DIAG |
|---|---|
| Queue, retry times, update of an earlier request, one ITMS website per request | Same |
| Test events and delivery report to the Hub | Same (Hub mode) |
| Report, history on the computer | Yes |
| Final Testing, Mark as Sold and Shipped, QC and software departments, handover | **No.** Use the Windows tool |
| Windows and Office activation, drivers, installers, Wi-Fi passwords, USB sync, sealed Hub inspections | N/A or Windows only |

## A Windows agent later

The website needs no change. A Windows agent registers the `bbtechdiag` address, accepts `scan?v=1&n&k&o&m&b` only for built-in websites, and opens
`<website>/agent#v=1&n=<n>&s=<HMAC-SHA256(k, n + "." + d)>&d=<base64url JSON>`. The JSON is `bbtech.diag-agent/1` (`web/src/lib/core/report.ts`) with
`platform: "windows"`. The Laptop Tool's DetectionResult already holds the values. Until then a Windows computer can be entered by hand or by report
file, and all browser tests work.
