# Technician Guide

## Every laptop

1. Plug in the BBTECH USB and open **BBTech Laptop Tool.exe**.
2. The app checks its activation, this computer and the USB by itself. You see **Choose your department**.
   - You are **not** asked for your name, employee ID, PIN or password, and you never register yourself.
3. Pick the department you are working for now. Its dashboard opens and the laptop is detected automatically.
4. Click a card → do the test → **PASS** or **FAIL**. Results are saved immediately with the time.
5. Press **Save inspection** (Hardware) or **QC PASS / QC FAIL** (QC). The app asks
   **"Who performed this inspection?"** — choose your name from the list the administrator set up in the
   bbtech Inspection Hub (your department's people are listed first; type to search).
   - If you are registered in another department, the app warns **Department mismatch**:
     **Go Back** to choose another name, or **Proceed Anyway** to record cross-department work. Proceeding is
     stored on the inspection and shown to the administrators.
6. After saving, the app returns to **Choose your department** for the next laptop.

| Workflow | Cards |
|---|---|
| Hardware | Battery, Storage, RAM, Display, Keyboard, Touchpad, then advanced tests (Camera, Microphone, Speaker, Wi-Fi, Ports, Headphone, Bluetooth, Mouse, Physical, Other) |
| Software | Drivers, Display, Keyboard, Mouse, Scroll, Hotkeys, Touchpad, Audio, Microphone, Camera, Office install, Windows/Office activation |
| QC | Checklist + what Hardware and Software did + **QC PASS / QC FAIL** |

The department names (for example Laptop Service, Quality Control, Technical Support) come from the Hub; each opens
one of these workflows. Hardware and Software/QC are independent: no forced handover.

## The bar at the top

| Indicator | Meaning |
|---|---|
| Activated / Activated (offline) | The Hub confirmed this USB on this computer; offline means the last confirmation is still within the administrator's allowance |
| USB BBT-USB-… | This is a registered BBTECH USB |
| Internet / Hub connected | A network is available / the Hub answered |
| Config up to date | Settings and the employee list match the Hub |
| Backing up… / Backup pending: n / Backup completed | Inspections uploading / waiting / all confirmed by a Hub receipt |
| Update available | An administrator can install it from USB & Sync → Updates |
| USB authorization problem | Ask an administrator (the USB is held, blocked or revoked) |

Backups run automatically when the USB is in use and the internet is available; there is no Sync button to remember.

## Messages you may see

| Message | What to do |
|---|---|
| Activate this USB | Only an administrator can activate a USB. Call one. |
| Waiting for administrator approval (computer reference XXXX-XXXX) | The USB is used on a new computer. An administrator approves it in the Hub. |
| Connect to the internet | The offline allowance is used up, or this computer/stick was never confirmed. Connect once. |
| No employees have been received | The employee list has not reached this USB yet: connect to the internet. |
| Results cannot be saved | The laptop could not be identified (no serial) or matches two laptops. Call an admin. Do not test. |
| QC PASS is not possible yet | The list shows exactly what is missing or failed. |
| Not ready for ITMS | QC PASS is missing (or the latest decision is FAIL). |

You never need Device Manager, CMD or PowerShell.
