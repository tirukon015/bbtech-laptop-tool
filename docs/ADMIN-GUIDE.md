# Admin Guide (version 2.3)

**The bbtech Inspection Hub website is the only administration system.** The desktop app has no administration
screens, no admin PIN and no place to type server addresses or keys. Every change below is made in the Hub, recorded
in its audit log with your name and the time, and reaches each USB automatically at its next sync.

Sign in at `https://inspection.neksdev.tech/dashboard`. Colour theme, sign-out and
**Collapse menu** are at the bottom of the sidebar.

## Hub areas

The sidebar is grouped: **Monitor** (Overview, Inspection history, Laptops, Hardware history, Returns, Analytics) · **People & devices**
(Employees, Departments, USB devices, Activations) · **Configuration** (General Testing, Remote configuration, Wi-Fi,
Updates, Settings) · **Data & system** (Sync & backup, Server backups, Storage & recovery, API Connections, ITMS submissions, Read access keys, Audit, System health) ·
**Sign-in** (Sign-in accounts, Sign-in & email, My account). On a phone or narrow window it opens with the **Menu** button. Required fields are marked with a red \*.

| Area | What you do there |
|---|---|
| Overview | Figures for the chosen period, what needs attention, system status, inspections per day, the latest inspections |
| Hardware history | Find a laptop by serial, asset number, model or part serial; see its hardware and every scan; review changes; ask for a new scan; compare scans ([HARDWARE-HISTORY.md](HARDWARE-HISTORY.md)) |
| Returns | Compare a returned laptop with its original hardware and write down the findings. Open a return from the laptop's hardware page; print the page for a report |
| Read access keys | Keys with which other BBTech systems read from the Hub. A key is shown once; revoke it here |
| API Connections | The ITMS websites laptops are sent to (Super Admin). See [API-CONNECTIONS.md](API-CONNECTIONS.md) |
| Sign-in accounts | Invite an administrator by email, suspend or allow sign-in |
| Sign-in & email | Whether Google sign-in and email work, test email, messages sent ([AUTHENTICATION-SETUP.md](AUTHENTICATION-SETUP.md)) |
| My account | Your email address, password, Google sign-in and signed-in devices |
| Activations | Every computer each USB has been used on; revoke a computer; approve one when binding is on |
| USB devices | Register a USB (label; home department optional; **no employee assignment**: a USB is a shared device), enrollment code, status (active, suspended, lost, retired), replace (re-enroll), hardware evidence, identity hold, **technician codes**, sync and backup state, history |
| Employees | Register (name, role, status, departments: the Hub **generates the employee ID**, BBE-0001, BBE-0002, …), edit name/role/departments, enable/disable, **history** (every inspection they performed, as sealed) |
| Departments | Create, rename, order, retire; workflow (Hardware, Software, QC, E-Commerce or **CHECKLIST**); the department's **Checklist** |
| General Testing | Per built-in test and per area (Hardware, Software, QC): offered, mandatory, Advanced-only, skip allowed, order |
| Inspection history | Every stored inspection: work (General / Departmental), mode, department, performer, cross-department, backup receipt, ITMS state |
| Analytics | General vs Departmental, inspection department vs performer's registered department, employees, models, tests |
| Sync & backup · Server backups · Storage & recovery | USB uploads and receipts; nightly server backups; USB free space and records not yet backed up; formatting and recovery history |
| Remote configuration · Wi-Fi · Updates | Settings per scope (all, department, USB); BBTECH Wi-Fi networks; desktop releases (checksum-verified) |
| ITMS submissions · Audit · Settings | What each USB sent to which ITMS website and how it ended; every administrative change; policy switches |

Tables with more than 8 rows have a search box, sorting by column and **Save as CSV**. Inspection history and Audit search all
records, 100 per page, and **Save all matches as CSV** exports everything that matches (up to 50,000 rows). All times are in the reporting
time zone.

## A new BBTECH USB (one time)

1. **USB devices** → *Activate a USB* (Super Admin): its name and the ITMS website it sends to. The enrollment code
   is shown at once (shown once, works once). An ITMS website must be enabled under **API Connections** first.
2. Copy the EXE onto the stick, start it on any computer, enter the code → **Activate**. Nothing else: the Hub
   address is built in and the USB receives its own credential (unique, revocable, stored encrypted on the stick).
3. From then on the USB works on **any compatible computer** and needs no further setup. See
   [USB-ENROLLMENT.md](platform/USB-ENROLLMENT.md).

An unknown USB cannot register itself: without a code from the Hub nothing works.

## Policies (Settings)

| Switch | Meaning |
|---|---|
| `activation.require_computer_approval` | `false` (default): portable. `true`: binds USBs to computers you approve in Activations (also offline) |
| `activation.max_computers_per_usb` | 0 = no limit; otherwise extra computers wait for approval |
| `activation.offline_days` | Days the app works without reaching the Hub after its last confirmed check (0 = must be online) |
| `updates.minimum_version` | Older apps must update first |

Revoking a USB (status *lost* or *suspended*) or a computer takes effect at its next connection; offline it stops at
the end of the offline allowance.

## Technician codes (replace the old USB admin PIN)

Protected operations on the desktop (preparing to format, recovery, installing or undoing an update, viewing the
local audit log, deleting a wrong record) ask for a **technician code**. Create it on the USB's page: one use, that
USB only, valid 30 minutes; the app checks it online and unlocks those operations for 15 minutes. Codes are stored
only as hashes; creating and using them is audited.

## Departmental Work

Set a department's workflow to **CHECKLIST**, then open **Departments → Checklist**: add tasks with instructions,
expected result, mandatory/optional, *Not applicable allowed*, evidence (none, comment on fail, comment always) and
order. Each save publishes a new test-configuration version (hash-verified on the USB). Removing a task keeps its
definition for history. Departments with Hardware/Software/QC/E-Commerce workflows open those screens instead.

Every employee may do General Testing and any department's work. Cross-department work is recorded with both
departments and the employee's acknowledgement; analytics show it separately.

## Employees

Changing an employee's **ID** or name never rewrites history: each record keeps the name, ID and departments as they
were when it was sealed, and is linked to the employee by a permanent internal reference, so the history page still
finds it. Disabled employees disappear from the Finish list after the next sync.

## Wi-Fi

**Wi-Fi** lists the BBTECH networks employees install with the desktop's Wi-Fi tool. Passwords are encrypted at
rest on the server (key directory outside the releases), never shown again after saving, delivered only to
registered USBs over HTTPS with a SHA-256 check, and kept on the USB only in its encrypted settings.

## Records

- Final QC decisions can never be deleted; a wrong checklist record can be deleted with a technician code (audited).
- Backup states on the USB: Pending, Uploading, Backup confirmed, Retry required, Integrity failure, Server rejected.
  Only a verified Hub receipt counts as a backup. Local copies are cleaned only after a receipt and past retention.

## New in 2.4.0

- **API management** and **Allow direct ITMS submission** on a USB's page: [ITMS-DIRECT-SUBMISSION.md](ITMS-DIRECT-SUBMISSION.md).
  Enter a credential only on this page, over HTTPS; never send it by chat or email. It is not shown again after saving.
  If a permitted USB may be lost: withdraw its permission **and** replace the credential.
- **Laptop status**, **QC approvals**, **E-commerce Final QC**, **Change approvals**:
  [LAPTOP-STATUS-AND-FINAL-QC.md](LAPTOP-STATUS-AND-FINAL-QC.md). Keep at least two administrator accounts, or a
  recorded hardware change can never be approved.

## New in 2.4.2

- **Departments** table on the Overview and on **Laptop status**: laptops per department (Hardware, Software, QC,
  E-Commerce, all departments) and state, counted from each laptop's latest inspection. Click a figure for its list.
- A laptop's page shows the inspection number, each department's state and record, and all inspections of the
  laptop. **Save as new inspection** is done in the tool; the Hub then counts only the new inspection, and keeps
  every earlier record. See [LAPTOP-STATUS-AND-FINAL-QC.md](LAPTOP-STATUS-AND-FINAL-QC.md).
- Deploying Hub 2.4.2 applies migration 020 (one new table, the status view replaced by a wider one). Take the
  backup first, as for every deployment. Desktop 2.3.1 and 2.4.0 keep working with Hub 2.4.2.

## New in 2.12.0

- **API Connections** (System Settings): one page for every ITMS website. Add, test, enable, disable, remove.
- **Activate a USB** asks which ITMS website the USB sends to. Each USB has exactly one; only a Super Admin changes it.
- Only a Super Admin can activate a USB or change a USB's status, credential or ITMS website.
- Full description and first set-up: [API-CONNECTIONS.md](API-CONNECTIONS.md).
