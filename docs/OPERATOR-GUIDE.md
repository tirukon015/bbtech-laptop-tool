# Technician Guide (version 2.3)

The desktop app is a simple tool for doing the work. Everything administrative (employees, departments, USBs,
tests, Wi-Fi, updates) is done by administrators in the **bbtech Inspection Hub** website, never in the app.

## Every laptop

1. Plug in the BBTECH USB and open **BBTech Laptop Tool.exe** (from the USB, or from a copy on the computer while the
   USB is plugged in).
2. The app checks its activation, this computer and the USB by itself. You see the start screen with two groups:
   - **General Testing**: *Hardware Inspection* and *Software/QC Inspection*. Anyone may do these, whatever their
     department.
   - **Departmental Work**: one card per department the administrator set up. Anyone may work for any department;
     the department you pick is the work's context, not a permission.
   - You are **not** asked for your name, employee ID, PIN or password, and you never register yourself.
3. Do the work:
   - Hardware Inspection: the laptop is detected automatically; click a test, do it, then choose the result (see below).
     Keyboard, Touchpad, Display, Screen Colour, Battery and SSD are the default tests; Camera, Microphone, Speaker,
     Network and Ports are under Advanced Testing. Values the laptop does not report are shown as Not available, never guessed.
   - Software/QC Inspection: the Software checks and the QC decision.
   - A department's checklist (departments whose work is a checklist): each task shows its instructions and the
     expected result; mark **Pass**, **Fail** or **Not applicable** (when allowed). A failed task needs a comment
     when the administrator asked for one. Mandatory tasks must be answered before Finish.
4. **Finish Inspection** asks **"Who performed this inspection?"**: choose your name from the list the administrator
   set up (type to search).
   - In Departmental Work, if you are registered in a different department the app asks: *"The selected employee
     belongs to a different department from the department selected for this inspection. Do you want to continue?"*
     **Go back** to choose another name, or **Proceed anyway**. Proceeding records both departments and your
     acknowledgement. General Testing never asks this.
5. After saving, the app returns to the start screen for the next laptop.

The menu on the left is always there: **Start** goes back to the start screen, the other entries open the screens of this
session, *Detect specs* and *Wi-Fi*. *USB & Sync*, the light or dark theme and *About* are at the bottom. **Show icons only**
makes the menu narrow; the app remembers it.

The **specification** of the laptop is open at the top of every work screen. *Copy* puts the serial number or the whole
list on the clipboard; *Rescan* reads the hardware again.

## Which result to choose

| Result | When |
|---|---|
| **PASS** | You did the test and it works |
| **Warning** | It works, but the next person should know something. Write it in the note |
| **FAIL** | It does not work |
| **Could not check** | You tried, but it cannot be judged here, for example because Windows reports no value |
| **Skip** | Not done |

When a result is not possible, the app says why and what to do. "Not supported" in the touchpad test means that the driver
cannot show this; it is not a fault. Use the touchpad itself in that test: a mouse is not counted.

## When an administrator asks for a hardware scan

A notice at the top says who asked. The scan reads the hardware only and runs while you keep working. If a test is open, it
waits until you close it.

## Backups happen by themselves

Inspections are saved on the USB first and work offline. They are sent to the bbtech Inspection Hub automatically
(at start, every 15 minutes, when the internet comes back and after each inspection); the same pass brings the
latest employees, departments, General Testing tests, checklists and policies, and checks for a newer approved
version. You never need to open a Sync page. The top bar says **Synced 10:42**, or **Offline: using the saved
configuration** (you can keep working; inspections wait safely on the USB). A record counts as backed up only when
the Hub confirms it with a receipt. Moving the USB to another computer is fine: it keeps its identity and nothing is
sent twice. *USB & Sync* shows the details; *Sync now* only starts it sooner. An **Update x.y.z available** notice
means a newer version is approved; it is installed from *USB & Sync → Updates*, never during an inspection.

Any registered BBTECH USB may be used by any employee: at **Finish** you choose your own name. If your name is not
listed, check the search box; if the list is empty, your administrator has not registered employees in the Hub yet.

The hardware information of each laptop is kept on the USB and sent the same way. Send it (*Sync now*) before formatting a USB.

## The status at the top right


| Indicator | Meaning |
|---|---|
| Activated / Activated (offline) | The Hub confirmed this USB; offline means the last confirmation is still within the administrator's allowance |
| USB BBT-USB-… | This is a registered BBTECH USB |
| Internet / Hub connected | A network is available / the Hub answered |
| Config up to date | Settings, tests and the employee list match the Hub |
| Backing up… / Backup pending: n / Backup completed | Uploading / waiting / all confirmed by a Hub receipt |
| Update available | A technician can install it from USB & Sync → Updates with a code from the Hub |
| USB authorization problem | Ask an administrator (the USB is held, blocked or revoked) |

## Messages you may see

| Message | What to do |
|---|---|
| Activate this USB | Only an administrator can activate a USB. Call one. |
| Waiting for administrator approval | Only when your company binds USBs to approved computers: an administrator approves this computer in the Hub. |
| Connect to the internet | The offline allowance is used up. Connect once. |
| No employees have been received | The employee list has not reached this USB yet: connect to the internet. |
| This department has no checklist yet | An administrator publishes it in the Hub; it arrives at the next sync. |
| Technician authorization | A protected operation (formatting preparation, recovery, update install, audit log, deleting a record) needs a one-time code from an administrator. |
| Results cannot be saved | The laptop could not be identified (no serial) or matches two laptops. Call an administrator. |

You never need Device Manager, CMD or PowerShell.

## New in 2.4.0

- **Home** has two buttons. **DETECT** reads the laptop and can send it to ITMS. **TEST** is for checking it.
- **TEST → General Testing**: a quick check of any laptop. It does not count as Hardware, Software or QC work.
- **TEST → Departmental Testing**: choose the department the work is for. Choose your name when you finish.
- **Send to ITMS** (in DETECT): works when your administrator has allowed this USB. "Received by ITMS" means ITMS
  has the laptop. "Waiting to be sent" means it is saved on the USB and goes out by itself when the connection is
  back; you do not need to send it again. If it says "Not allowed", ask your administrator.
- **QC PASS** can be recorded only by a QC approver. Anyone may record QC FAIL.
- You never type an address, a key or a password.

## New in 2.4.2

- **No menu at the side.** **Back** is at the top left (or press Alt+Left) and returns to the screen you came from.
  **More** at the top right holds Wi-Fi, USB & Sync, the light or dark theme, and About.
- **Every work screen shows the inspection**: its number, **Latest**, and the state of Hardware, Software, QC and
  E-Commerce with who completed it and when. Pending = nothing saved yet. In progress = tested but not saved, or
  tested again after saving. Completed = saved with every required test passed. Failed: rework = something failed.
- **Save inspection** when your department's tests are done, and choose your own name. Hardware and Software each
  have their own Save inspection. Your save completes only your department.
- **QC PASS** is refused for anyone who is not a QC approver; nothing is saved and the message says who may record it.
- **Save as new inspection** (on the work screen or in History): use it when a laptop comes back and must be
  inspected again. Say who starts it and why. The earlier inspection stays as it was and stays in History; the new
  one starts with every department Pending, and every test is done again.
- **DETECT → Start inspection** opens TEST for the laptop you just read.
