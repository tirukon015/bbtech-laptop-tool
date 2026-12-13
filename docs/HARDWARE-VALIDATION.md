# Validation on real hardware

**Nothing on this page has been checked on a real laptop yet.** The automated tests use invented hardware, and the Windows test machine is
a virtual machine without touchpad, battery or camera. Fill in the table during the first supervised trial.

## What has been proven without hardware

| Area | Proven by | Says nothing about |
|---|---|---|
| Program starts, every screen opens, closes normally | Real EXE on a Windows 11 virtual machine | Other Windows versions, laptop drivers |
| Reading rules: battery health from full and design capacity, missing is not faulty, no invented serials | Unit tests | What real firmware reports |
| Comparing scans, requested scan, sync, return | Tests against a real Hub with invented laptops | Real part serials |
| Touchpad and keyboard rules | Simulated input | Real devices and Fn keys |

## Trial: at least one laptop per column

Write PASS, FAIL or "not reported" (the laptop does not give this value: not a fault), with the model and the Windows version.

| Check | How | Lenovo | Dell | HP | Other |
|---|---|---|---|---|---|
| Start from USB, activate, sync | INSTALL-AND-ACTIVATE.txt | | | | |
| Serial, system UUID, mainboard serial | Compare with the sticker and the BIOS | | | | |
| RAM: size, slots, part serials | Compare with the modules | | | | |
| SSD: model, serial, health | Compare with the label | | | | |
| Battery: design, full, health, cycles | Compare with `powercfg /batteryreport` | | | | |
| CPU, graphics, display, camera, Wi-Fi, Bluetooth, audio | Compare with Device Manager | | | | |
| Precision touchpad: move, click, scroll, two fingers | Touchpad test | | | | |
| Synaptics, ELAN or ALPS touchpad | Touchpad test | | | | |
| External mouse is not counted | Move it during the touchpad test | | | | |
| Touchpad switched off: no FAIL without confirmation | Fn key or BIOS | | | | |
| Every key, Fn and media keys, Space and Enter | Keyboard test | | | | |
| Display, speakers, microphone, camera, USB ports | Hardware tests | | | | |
| Rescan after plugging in a USB device | Detect specs → Rescan | | | | |
| Export CSV and JSON | Detect specs → Export | | | | |
| Change one RAM module, scan again | The Hub lists it as replaced | | | | |
| Scan requested in the Hub: laptop online, then offline | Hardware history → Request a scan | | | | |
| Network cable out during an inspection, sync later | Nothing lost, nothing double | | | | |
| Update from 2.2.0 or 2.3.0, and back | Updates | | | | |

The app may be published to the sticks (`BBTech.Api publish-release`) after the first column has no FAIL.
