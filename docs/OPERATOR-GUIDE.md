# Technician Guide (version 2.0)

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
   - Hardware Inspection: the laptop is detected automatically; click a card, do the test, **PASS** or **FAIL**.
     Keyboard, Touchpad, Display, Screen Colour, Battery and SSD are the default tests; Camera, Microphone, Speaker,
     Network and Ports are under Advanced Testing. Values the laptop does not report are shown as Unknown, never guessed.
   - Software/QC Inspection: the Software checks and the QC decision.
   - A department's checklist (departments whose work is a checklist): each task shows its instructions and the
     expected result; mark **Pass**, **Fail** or **Not applicable** (when allowed). A failed task needs a comment
     when the administrator asked for one. Mandatory tasks must be answered before Finish.
4. **Finish Inspection** asks **"Who performed this inspection?"**: choose your name from the list the administrator
   set up (type to search).
   - In Departmental Work, if you are registered in a different department the app asks: *"The selected employee
     belongs to a different department from the department selected for this inspection. Do you want to continue?"*
     **Go Back** to choose another name, or **Proceed Anyway**. Proceeding records both departments and your
     acknowledgement. General Testing never asks this.
5. After saving, the app returns to the start screen for the next laptop.

Press **Start** (top left) to leave a screen and go back to the start screen. The **≡** button shows or hides the
menu on work screens.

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

## The bar at the top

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
