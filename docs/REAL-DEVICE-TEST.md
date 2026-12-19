# Trial on a real laptop before the Laptop Tool goes to the USBs

Use one USB and one laptop that may be inspected twice. Tick each line; stop at the first that fails and note what the screen said.

| # | Step | Expected |
|---|---|---|
| 1 | Copy `BBTech Laptop Tool.exe` (2.7.0, with tools) to the trial USB and start it | Title bar and About show 2.7.0 |
| 2 | Start with the network on | The app syncs; the Hub's USB page shows app version 2.7.0 and "last sync" now |
| 3 | Hardware scan | Model, serial number, processor, memory, disks and battery match the laptop's label and BIOS |
| 4 | SSD health | A health figure is shown, or "could not check" with a reason. Never a made-up value |
| 5 | Run the Hardware tests, fail one on purpose | The failed test is recorded as FAILED |
| 6 | Finish, choose the employee | The record is sealed; the summary shows a SHA-256 |
| 7 | Hub › Laptop Inspections | The inspection is there with the same SHA-256, the employee and outcome FAILED |
| 8 | Hub › Workflow & QC | QC PASS is refused for this laptop because a required Hardware test failed |
| 9 | Pull the network cable or switch Wi-Fi off, inspect again and Finish | The app says the record is kept on the USB and waits; nothing is lost |
| 10 | Network back on | The waiting record uploads by itself; the Hub shows revision 2 of the same inspection, not a second laptop |
| 11 | Hub › USB Management › the USB › Suspend, then sync on the laptop | The app says the USB is suspended and does not upload. Set it Active again afterwards |
| 12 | Only if ITMS is set up: allow the USB to send, Finish an inspection | The Hub's API & Environments page shows the sending with the environment it went to |

When all lines pass, the same EXE can be published to the Hub's stable channel (System Settings › Updates), which offers it to every USB at its next sync. Until then no USB is offered 2.7.0.
