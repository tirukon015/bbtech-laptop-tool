# Changelog

All notable changes to BBTech Laptop Tool. Dates are in YYYY-MM-DD format.

## [2.18.2] - 2026-12-23 - Delete an employee

Notes: [docs/RELEASE-2.18.2.md](docs/RELEASE-2.18.2.md).

Inspection Hub:
- **Employees** has a **Delete** button next to Disable. A deleted employee leaves every list (Employees, the
  Laptop Tool's name list at its next sync, accounts), is signed out, cannot sign in and cannot be brought back.
  Inspections, activity history and the audit log keep their name.
- Not offered on your own row; refused when it would leave the Hub without a Super Admin who can sign in; only a
  Super Admin deletes a Super Admin.

Laptop Tool: no change to the program; only the version number.

## [2.18.1] - 2026-12-23 - Email when a support report is sent

Notes: [docs/RELEASE-2.18.1.md](docs/RELEASE-2.18.1.md).

Inspection Hub:
- A new Help & Support report is announced by email to the people who handle reports (the Super Admin and
  administrator roles with "Make changes") who have a confirmed email address, except the person who sent it.
  The message carries the report number, who sent it, what it is about, urgency, subject, the start of the
  description and a button that opens the report. Images are not attached.
- It uses the Hub's existing email queue and SMTP settings. Without SMTP nothing is queued and reports work as
  before. No database change.

Laptop Tool: no change to the program; only the version number.

## [2.18.0] - 2026-12-23 - Help & Support in the Inspection Hub

Notes: [docs/RELEASE-2.18.0.md](docs/RELEASE-2.18.0.md).

Inspection Hub:
- **Help & Support** for everyone who can sign in: report a bug, a USB or Laptop Tool problem, a sign-in or data
  problem, a feature request, feedback or a suggestion, with up to five images. Each report gets a number
  (`HUB-REP-000001`); the person follows their own reports, comments and can reopen a resolved one.
- **All reports** for the people who may change the Hub: answer the reporter, internal notes, status, priority,
  assignment, search and filters.
- A report or image that is not the caller's answers "Page not found"; internal notes never reach the reporter;
  the timeline is append-only; images are checked by content and served only after the access check.
- Migration 038 (`support_reports`, `support_report_events`, `support_report_attachments`), additive.

BBTech Laptop Tool: no change (the 2.16.0 program with the new version number).

## [2.17.0] - 2026-12-23 - Role-based access to the Hub, downloads behind sign-in

Inspection Hub:
- Role-based access. A Super Admin decides per role, under System Settings > Roles & access: Open the Hub, Make changes
  (administrator roles only), Download the Laptop Tool. A role with nothing ticked cannot sign in. Checked on the server
  for every page and form; changes are written to Activity History.
- Sign-in accounts lists everyone whose role has access. A Super Admin can let a person in by entering their Google
  address ("Allow Google sign-in"); no email server is needed.
- Downloads: the Laptop Tool EXE of every version, inside the Hub, for signed-in people whose role has it. Each download
  is recorded. The public /downloads/ address no longer serves files.
- Migration 037 (`hub_role_access`), additive.

BBTech Laptop Tool: no change (the 2.16.0 program with the new version number).

## [2.16.0] - 2026-12-23 - Final Testing by employee name, Request Mark as Sold, tests inside Final Testing

Notes: [docs/RELEASE-2.16.0.md](docs/RELEASE-2.16.0.md). Needs an ITMS whose lookup names the feature
`named_tester`; with another ITMS the tool says so and starts and sends nothing.

- **No sign-in.** The ITMS login and the personal Laptop Tool code are removed from Final Testing and Mark as
  Shipped. The tester and the person who ships are chosen from the Inspection Hub's employee list.
- **E-Commerce team rule.** An employee of the E-Commerce team only chooses their name. Anyone else types their
  own full name to confirm; without it nothing is sent. No PIN, no code.
- **Request Mark as Sold in ITMS** from the tool when ITMS does not let the laptop be tested yet. After ITMS
  confirms the request, Final Testing starts. Sending again is the same request, never a second one.
- **The normal tests inside Final Testing**: a Tests card and "Run test" beside checklist items. A result fills in
  its checklist item (still changeable) and goes to ITMS with the Final Testing.
- The screen shows the tester by name and departments. ITMS records the name.
- A record saved by 2.15 still opens.
- Not checked on a physical laptop or against a live ITMS from this build; see the release notes.

## [2.15.0] - 2026-12-22 - Final Testing before delivery, Update Existing Laptop, Mark as Shipped

Notes: [docs/RELEASE-2.15.0.md](docs/RELEASE-2.15.0.md). The Laptop Tool part needs an ITMS with the Final Testing
routes (`/api/devices/final-testing/...`); with an older ITMS the tool says "This ITMS does not support Final
Testing updates yet" and changes nothing.

- **Final Testing before delivery**: a workflow of its own, separate from Hardware Testing and the first
  inspection, opened from Home, from TEST and from DETECT. The steps are always shown:
  Final Testing > Approval > Ready for Shipment > Shipped.
- **Find the existing ITMS laptop** by ITMS laptop ID, Stock ID or the hardware serial of the computer, never by
  model name. The ITMS record is shown and must be confirmed as the laptop on the bench. A different hardware
  serial stops the work; no serial on record, or several matches, need the Stock ID from the label.
- **Tester sign-in** with the ITMS login and a personal Laptop Tool code. The code is kept in memory only.
- **Checklist from ITMS**: Pass, Fail, Not tested, and N/A where ITMS allows it, a remark per item, overall remarks
  and issues. Results this tool already has are shown beside an item and offered; nothing is filled in.
- **Update Existing Laptop** sends the test to the laptop ITMS already has. "Send as New Request" is shown as not
  the action for an existing laptop. A failed update never becomes a new request.
- **Approval**: "Waiting for Final QC approval in ITMS (by a different person)" with Check approval.
- **Mark as Shipped**: only when ITMS allows it and a person who may ship has signed in. One shipment event per
  laptop round: a second click or a retry sends the same ids. "Shipped" is shown only after ITMS confirms.
- Everything is saved on the USB before it is sent. The first inspection flow and its ITMS request are unchanged.
- **Every test attempt goes to the Inspection Hub** ([docs/platform/TEST-EVENTS.md](docs/platform/TEST-EVENTS.md)):
  each time a test is run, by whom and when, repair notes, the selected test list, decisions and deleted records, not
  only the last result of each test in a sealed inspection. Earlier records of a laptop are sent when the laptop is
  on the bench again. Sealed inspections and what ITMS receives are unchanged. It needs an Inspection Hub that takes
  test records; with an older Hub they wait on the USB and nothing else is affected.
- A test run in a test window now also records when it began. How a result is decided did not change.
- The Final Testing client was run against the ITMS test website (Host STG): 45 checks, all passed
  (`tests/BBTech.FinalTesting.StgCheck`).

## [2.14.0] - 2026-12-22 - Blue top bar, minimal inspection overview, speaker test media

Notes: [docs/RELEASE-2.14.0.md](docs/RELEASE-2.14.0.md). Laptop Tool only; the Inspection Hub is the 2.12.2 program.

- **BBTech blue top bar restored** from the first version (navy to light blue gradient, white text), in both themes,
  together with the coloured test icons and status pills of 2.13.0.
- **Inspection overview is minimal by default**: inspection number, status, who has the laptop and the sales channel.
  **Details** opens the department steps, the handover actions and the links; the choice is remembered.
- **Test selection restored and extended**: Required / All tests, Add More Tests, Add New Test, Add Departmental
  Test, Add Tester, View Selected Tests, View Test History with a tester filter. Results are never rewritten.
- **Send to ITMS**: "Update the request in ITMS" beside "Send as a new request".
- **Fixed "BBTech test media is unavailable"**: the public download has no video clip (its licence is unknown), so
  the speaker and headphone tests had no media. The program now makes its own BBTech speaker test sequence and
  says which part is playing; a real failure says why.

## [2.13.0] - 2026-12-21 - Coloured test screens, simple touchpad test, sales channel (FC / SHP), hardware details

Notes: [docs/RELEASE-2.13.0.md](docs/RELEASE-2.13.0.md). Laptop Tool only; the Inspection Hub is the 2.12.2 program.

- **Design of release 2.2.0 restored** (2.3.0 had made it grey): every test icon has its own colour on Hardware,
  Software and QC; results are soft coloured pills; the inspection header has a coloured status badge and four
  tinted department steps; the QC readiness card is tinted by its state.
- **Touchpad**: the simple test of 2.2.0 is the default again. The step-by-step test is **Advanced Mouse Testing
  (optional)**: a button in the touchpad test, never required, never recorded as failed when it is left out.
- **Sales channel**: QC chooses **FC: Facebook & Carousel** or **SHP: Shopee** in the header of the QC screen. It
  is shown on every department screen and beside the QC decision, and "Sales channel: not selected" until chosen.
  Never chosen by the program; QC PASS asks for it.
- **ITMS**: the request carries the channel as `fc_shp`; without a choice the request is unchanged. ITMS already
  reads it (the reviewer's form opens with it selected), so ITMS and the Hub need no change.
- **Hardware details restored**: memory slots (used, total, empty), generation, rated and configured speed, every
  module; each drive's interface (NVMe, SATA), kind (NVMe SSD, SATA SSD, SATA HDD), maker and the drive count. Shown
  on DETECT with "Not reported" for what the laptop does not say, and sent to ITMS in Send to ITMS and in the QR
  Code (added keys only). They had stopped reaching ITMS in 2.12.0, when sending went direct.
- **QC screen refinement**: one icon set, small status marks, department steps without boxed icons, handover actions
  in one compact row.
- Fixed: the hardware recheck before delivery could start again without end when it could save nothing.
- No long dashes in new or changed text.

## [2.12.2] - 2026-12-21 - Inspection Hub: the whole workflow, as ITMS reports it

Notes: [docs/RELEASE-2.12.2.md](docs/RELEASE-2.12.2.md). Inspection Hub only; the Laptop Tool is the 2.12.1 program
with the new version number.

- **Dashboard**: the card "Workflow & QC" (QC counters from the USBs only) is replaced by **Workflow**: laptops
  inspected, waiting to reach ITMS, received by ITMS, then the stages ITMS reports: Pending initial QC, Hardware,
  Software, QC, E-commerce, Pending Final Inspection, Pending Final QC, Final check failed, Approved for delivery,
  Delivered, Rejected at initial QC. A laptop sent several times is counted once.
- **Nothing is assumed**: every stage after "Received by ITMS" is what the laptop's own ITMS website answered. When
  ITMS has not answered (not asked yet, unreachable, key refused, an ITMS without the status address) the laptop is
  counted under **Stage not available** with the reason, and the last stage ITMS did report is kept.
- **ITMS submissions**: new column **Stage in ITMS** with the QC channel (FC = Facebook & Carousell, SHP = Shopee).
- **How**: every 2 minutes the Hub asks each enabled ITMS website (`POST /api/devices/requests/status`) for up to
  200 confirmed requests, with that connection's own key. The question carries request ids only; the answer a stage
  word, the channel and a time. No inspection, price or customer passes through the Hub, the Hub does not forward
  inspections, and a connection is never asked about another connection's laptops.
- Migration 030 (additive: five columns on `itms_submissions`, one index). Undo script included.

## [2.12.1] - 2026-12-21 - Laptop Tool: faster start and sending, new Send to ITMS window

Notes and measurements: [docs/RELEASE-2.12.1.md](docs/RELEASE-2.12.1.md). Laptop Tool only; the Hub is unchanged.

- **Start**: a USB that was confirmed before opens from its saved activation, under the unchanged offline rule, and
  the Hub is asked in the background. The Hub's answer replaces the saved one as soon as it arrives; a suspended,
  revoked or lost USB is stopped then. Until the Hub answers, the header says "Confirming…", never "Connected".
  Without a usable saved activation the Hub is asked with one request instead of a whole sync pass.
- **Connections**: one open connection to the Hub and one to ITMS for the whole run, instead of a new one per request.
- **Identity**: the computer and USB evidence are read once and in parallel, without walking the partition
  associations. The evidence sent to the Hub is unchanged (compared on Windows CI).
- **Detection**: one WMI connection per namespace, duplicated questions asked once, battery and drive-health
  questions side by side. The progress box names what was found and what is still being read.
- **Send to ITMS**: new window (laptop, destination with environment, result). "Received" appears when ITMS answers;
  the Hub is told in the background. A Hub answer younger than 15 seconds is not asked for again.
- **ITMS submission permission per USB** (Hub and Laptop Tool): the list of ITMS websites, at activation and on the
  USB's page, has one more choice, "No permission (not approved for ITMS submission)". Such a USB is activated and
  inspects as any other, has no ITMS website, and is refused every address and key by the Hub. The Laptop Tool hides
  Send to ITMS and says "ITMS submission is not enabled for this USB." USB Management shows Enabled or Disabled and
  the website for each USB. This part needs the Hub of this version; the Laptop Tool part also works with Hub 2.12.0.
- **QR code window**: the code is at the top and always whole on the screen, the text is below it. The code is drawn
  with a whole number of screen pixels per square (it was resized by a fraction before). The window says where the
  code is scanned in ITMS: Devices, Inspection Queue, Physical Scanner or Camera Scanner. Scanned into Lookup Barcode
  the whole text is searched for as a serial number and ITMS answers "No Matching Device Found". The content of the
  code is unchanged and was read back with ITMS's own scanner library, decoder and intake check.
- Unchanged: the ITMS contract, request ids, duplicate protection, one ITMS website per USB, waiting and retry.

## [2.12.0] - 2026-12-21 - API Connections: one ITMS website per USB

Notes: [docs/RELEASE-2.12.0.md](docs/RELEASE-2.12.0.md). Guide: [docs/API-CONNECTIONS.md](docs/API-CONNECTIONS.md).

### Hub
- **API Connections** (System Settings): one page for every ITMS website. One form per connection: name,
  environment, website address, API key. Saving tests it against the website at once. A connection is switched on
  separately and only after a test that succeeded. Replaces API & Environments, the guided set-up, the default
  connection, backup connections and the delivery-queue pages.
- **One ITMS website per USB**, chosen at activation ("Which ITMS website should this USB connect to?") and shown on
  the USB list and the USB's page. No default and no group setting: a USB without one sends nothing to ITMS.
- **Super Admin only, decided by the server**: connections, activating a USB, a USB's ITMS website, status,
  credential and enrollment code. Other administrators can read these pages. Every change and every refused attempt
  is in the audit log.
- A production address must be `https://`. The environment of a connection in use cannot be changed.
- **ITMS submissions**: what each USB sent, to which website and environment, and how it ended. Inspection lists
  show the same state per inspection.
- Migration `029`: each USB that was allowed to send gets the connection it used until now as its own. The relay
  and non-ITMS connections are switched off and have no screen. Previous values are kept for the rollback script.
- Removed from the screens, not from the server: the Hub relay and employee performance reporting.

### Laptop Tool
- A laptop waiting to be sent is bound to the USB's ITMS website when it is saved, and is never sent to another
  one, also when it was never tried. The message names both websites.
- Screens name the one destination: "ITMS website: House Test (TEST)". Nothing about the destination can be set
  in the Laptop Tool.

## [2.11.0] - 2026-12-21 - Handover in both directions, keyboard layouts per model, who tested what

Notes: [docs/RELEASE-2.11.0.md](docs/RELEASE-2.11.0.md).

Not deployed. Migration `028` (additive) has run only on a test database. Nothing in this version has been run on a
real laptop yet: the automated tests simulate the hardware.

### Laptop Tool
- **Handover**: hand a laptop forward, send it back, or transfer it to any department (Hardware, Software, QC,
  E-Commerce) with a reason. A department that gets a laptop back is open again; its earlier results are kept and
  who reopened it, and why, is recorded. Every transfer is added to the laptop's history.
- **Issue reports**: a problem with a laptop is recorded in its history and sent to the Hub. ITMS has no endpoint
  for issues, so they stop at the Hub.
- **Keyboard test**: draws and counts only the keys of the detected model. Catalogue of 11 model families (Lenovo
  ThinkPad, Dell Latitude and XPS 13, HP EliteBook and ProBook) taken from manufacturer guides and photos of genuine
  parts. Any other model gets a generic layout marked "NOT verified" that expects only keys every laptop has. A key
  can be marked not working, or not on this keyboard.
- **Who tested**: test tiles show the employee who saved the result ("Pass (Riyad)"), with a Details window.
- **USB port test**: records name, manufacturer, model, capacity, vendor/product id and serial of the device as
  Windows reports them; a value Windows does not report stays empty.
- Hardware completes on its six configured tests; WARNING counts as done in the QC gate.
- Main actions show an icon beside their label and a tooltip. The top bar stays; there is no sidebar.

### Hub
- Stores handovers and issue reports (migration `028`) and lists them in the laptop's timeline. A Hub older than
  2.11 refuses these two event types; they wait on the USB without holding back other events.
- A transfer is shown in the history at once, but the department is shown as open again only when new work is saved.

## [2.10.0] - 2026-12-19 - ITMS readiness, permanent USB identity, speed

Notes: [docs/RELEASE-2.10.0.md](docs/RELEASE-2.10.0.md). Measurements: [docs/PERFORMANCE-2.10.0.md](docs/PERFORMANCE-2.10.0.md).
Issues: [docs/ISSUE-REGISTER.md](docs/ISSUE-REGISTER.md).

### Hub
- **ITMS readiness**: permission and sending state shown separately, the first real problem named with who fixes it
  and where (not configured, test required, inactive, sending disabled, suspended). USB page and list show the
  effective state. The older API & Environments form can no longer switch on an untested connection.
- **Permanent USB id** (migration `027`, trigger only), rename (audited), search and filters, copy id, printable
  labels with a QR code that holds no secret.
- **Speed**: 100 rows per page on Laptop status and ITMS delivery, prefetch on hover (speculation rules), no
  cross-fade, at most 40 database connections.
- USB list fits the screen; one card per USB on phones.

### Laptop Tool
- Permission and sending state on separate lines, exact reason, **Refresh permission**.
- USB id and name in the top bar, start screen and USB & Sync; the name follows a rename in the Hub.
- Finds an enrolled USB SSD that Windows reports as a fixed disk.
- A Hub-registered USB no longer calls the older `/v1` API (every call was refused).

## [2.9.0] - 2026-12-19 - One integration platform: ITMS and employee performance

Notes: [docs/RELEASE-2.9.0.md](docs/RELEASE-2.9.0.md). Details: [docs/INTEGRATIONS.md](docs/INTEGRATIONS.md).

### Hub
- **Connections** in four sections (ITMS, Employee performance, Cloud services, Custom integrations), several
  connections per service with a permanent ID, a six-step guide (type, address, sign-in, real test, save, activate).
- **Employee performance reporting**: per-employee figures for closed periods, scheduled or on request, idempotent,
  names and departments only when allowed. Format `bbtech.employee-performance/1`.
- **Delivery queues** for ITMS and performance with bounded retries, retry and cancel, and every attempt recorded.
- **Routing and backup**: USB, group, default; backup only in the same environment and only after certain non-delivery.
- **Address guard** against server-side request forgery; internal services only by explicit authorisation.
- Migration `026` (additive) with a tested undo script.

## [2.8.0] - 2026-12-19 - Speed, Connections, security, code signing

Notes: [docs/RELEASE-2.8.0.md](docs/RELEASE-2.8.0.md).

### Hub
- **Speed**: at 60,000 inspections the slowest pages went from 3.9 s to under 0.2 s; all 31 main pages together from
  11.7 s to 1.1 s. Laptop status is kept by the database instead of recomputed on every read (migration `024`).
  Server-Timing on every response; slow requests are logged.
- **Connections** (System Settings): a card per connected system and a four-step guide: choose, details, a real test
  with a plain answer, then activation as a separate step.
- **Security**: sign-in lockout holds under simultaneous attempts; sessions end after 2 hours unused; credentials,
  accounts, updates and Hub-wide settings are Super Admin only on the server; corrections only from the USB that made
  the record; rate limits for enrollment and per address; optional two-step sign-in (migration `025`); commands
  `retire-account` and `reset-two-step`.
- **Signed releases**: the stable update channel takes only a program signed by the expected publisher (migration `023`).

### Laptop Tool
- A signed program installs an update only if it is signed by the same publisher.

### Build
- Code-signing pipeline: `build/sign.sh`, `build/verify-release.ps1`, the "Release (Windows, signed)" workflow, and a
  signing rehearsal on every change. See docs/CODE-SIGNING.md.

## [2.7.0] - 2026-12-19 - USB groups, employee trends, dialogs and messages

Notes: [docs/RELEASE-2.7.0.md](docs/RELEASE-2.7.0.md).

### Hub
- **USB groups** (USB Management › Groups): a named set of USBs that can share one ITMS profile. A USB sends to its
  own profile, else its group's, else the default. A group never changes a USB's status, credential or permission to
  send. Only a Super Admin chooses a group's profile. Every change is in the audit log. Migration `022_usb_groups.sql`
  (additive).
- **Employee performance**: a trend line and the pass rate beside each employee; passed, failed and incomplete per
  day on each employee's page.
- **Dialogs and messages**: a confirmation opens as a dialog of the page, and the result of an action appears as a
  message that leaves by itself (a refusal stays until closed). Both are an enhancement: without scripts the
  browser's own question and the notice in the page are used.
- Short page and card transitions, switched off under "reduce motion".
- Checked in Chromium 131, Firefox 132 and WebKit 18.2 (Safari's engine).
- Fixed: a long account name ran over the sign-out button; initials no longer use punctuation.

### Desktop
- No change in behaviour. Rebuilt as 2.7.0 so the Laptop Tool and the Hub carry one version.

## [2.6.0] - 2026-12-19 - Inspection Hub: new interface on one design system

Notes: [docs/RELEASE-2.6.0.md](docs/RELEASE-2.6.0.md). Design system: [docs/HUB-UI-2.6.md](docs/HUB-UI-2.6.md).

### Hub
- New application shell: floating navy sidebar with grouped sections, counts where something waits, today's inspections
  and the account at its foot; a top bar with search, USB sync state, theme and a "New" menu.
- One design system (colours from the BBTech logo, Urbanist font served by the Hub, cards, tables, pills, tabs, forms).
- Dashboard as cards: five figures with the trend, Needs attention, Recent inspections, Workflow & QC, Quick access.
- System Settings: its 13 pages as a list beside the page. API profiles as cards.
- Sign-in page in the same blue and font.
- No route, rule or table changed. No migration. Content security policy: `font-src 'self'` added.

### Desktop
- Unchanged from 2.5.0.

## [2.5.0] - 2026-12-19 - API & Environments: several API profiles, a profile per USB, one way to ITMS

Notes: [docs/RELEASE-2.5.0.md](docs/RELEASE-2.5.0.md). Guide: [docs/API-ENVIRONMENTS.md](docs/API-ENVIRONMENTS.md).

### Hub
- System Settings, **API & Environments** (was API management): any number of profiles (ITMS, Inspection Hub, Cloud,
  Other) in an environment (staging, production, cloud, custom, test), each with its own encrypted credential,
  credential type (API key header, bearer token, user and password), timeout, connection test, last success, last
  sending and last error. One default per kind. A setup list shows what is still missing.
- A USB can have its own ITMS profile; the others use the default. Every sending records its profile and environment.
- One address cannot be saved in two environments.
- One way of sending to ITMS: from the laptop (default) or the Hub relay. The other one refuses to send. The relay
  reads the default ITMS profile.
- An admin API key with named administrators (`assign-operators`) is refused to anyone else.
- Updates page: the program versions the USBs run now, against the version offered to them.
- Latest sendings: a laptop received more than once in one environment is pointed out.
- Migration 021, additive. New web routes under `/dashboard/api`. `/v2/itms/permission` and `/v2/itms/credential`
  have new fields; no field was removed or changed.

### Desktop
- Uses the profile's credential type, header and timeout.
- A request that was tried in one ITMS environment is never sent to another under the same request id.
- Reports the profile and environment of each sending to the Hub.

## [2.4.3] - 2026-12-19 - Inspection Hub with seven sections; first release of the 2.4 line

Contains everything of 2.4.0-rc1 and 2.4.2-rc2 (never released on their own) plus the Hub's minimal interface.
Notes, limits and install steps: [docs/RELEASE-2.4.3.md](docs/RELEASE-2.4.3.md). Mapping of every earlier Hub page:
[docs/HUB-MINIMAL-UI.md](docs/HUB-MINIMAL-UI.md).

### Hub
- Sidebar with seven sections (Dashboard, Employees & Performance, Laptop Inspections, USB Management, Workflow & QC,
  Reports, System Settings); each section's pages are tabs. Every earlier address still works.
- Dashboard: five figures, Needs attention and the trend. All other figures are on the new Reports page.
- Employee performance by employee reference and latest revision, with a period and a daily trend.
- Inspection history lists current revisions; superseded ones on request; the CSV names the revision.
- USB devices: row actions (Open, Suspend, Mark lost, Retire, Revoke credential) with a confirmation page; retired
  USBs hidden unless asked for; retire, revoke and Windows eject explained.
- No route under `/v1`, `/v2`, `/v2/admin` or `/api/v1/hardware` changed. No new migration (001 to 020).

### Desktop
- No change since 2.4.2-rc2 except the version number.

## [2.4.2-rc1] — 2026-12-15 — Minimal desktop design, inspections per laptop, departments counted in the Hub

Release candidate on branch `design/v2.4.0-minimal-ui` (pull request 6). Contains 2.4.0-rc1. Not deployed; 2.3.1 is
unchanged. There is no 2.4.1. Full notes, limits, test and install steps: [docs/RELEASE-2.4.2.md](docs/RELEASE-2.4.2.md).
**Not yet run on a real laptop; nothing was sent to the real ITMS.**

### Desktop
- No sidebar: top bar with Back, title and a More menu. Home with DETECT and TEST only. Tests as tiles.
- DETECT: name, key values, detail areas that open on request; Export menu; Start inspection.
- Inspections per laptop: every department (Hardware, Software, QC, E-Commerce) has its own state from its own
  saved record, with the employee and time. Software has its own Save inspection.
- Save as new inspection: a new inspection ID for the same laptop, linked to the previous one; nothing copied,
  nothing changed in earlier inspections.
- General Testing saved by 2.4.0 or older no longer counts for a department.
- QC PASS by someone who is not a QC approver is also refused at save, not only in the dialog.
- A Hardware save after rework of one test carries the other tests' latest results of the same inspection.
- Scrolling (rc2): two-finger and smooth-wheel scrolling moved a full step for every small wheel message and raced
  through the page. The distance now follows the size of the message; one notch of an ordinary wheel moves as before.

### Hub
- Departments table on Overview and Laptop status; department columns and filter in the list; inspection number,
  department states and all inspections on the laptop's page. Counted from each laptop's latest inspection.
- New routes for the tool: `POST /v2/laptops/work-events`, `GET /v2/laptops/work-status`. Existing routes unchanged.
- Migration 020, additive: table `laptop_work_events`; view `laptop_work_status` with new columns.

## [2.4.0-rc1] — 2026-12-15 — Direct ITMS sending under Hub control, Home with DETECT and TEST, laptop status, Final QC

Release candidate on branch `feat/v2.4.0`. Not deployed; 2.3.1 is unchanged. Full notes, limits, test and install steps:
[docs/RELEASE-2.4.0.md](docs/RELEASE-2.4.0.md). **Not yet run on a real laptop; nothing was sent to the real ITMS.**

### Desktop
- Home with two modules, DETECT and TEST, and a status line. TEST → General Testing or Departmental Testing.
- Send to ITMS sends directly to ITMS under the Hub's separate permission; the key is held in memory only. Waiting
  laptops stay on the USB and are retried. ITMS settings saved by 1.x are kept and never used.
- DETECT: temperature sign fixed, separate fields, full SSD details, clearer history message.
- QC PASS only by a QC approver; General Testing makes no QC decision.
- Bundled tools restored in the "with tools" package.
- Translation layer for new screens.

### Hub
- API management (encrypted credential, masked, Super Admin only, connection test, audit) and the per-USB permission
  to send to ITMS, off by default. Migration 018.
- Laptop status from records, QC approvals, E-commerce Final QC, hardware change approval by a second person.
  Migration 019. Both migrations are additive.

## [2.3.1] — 2026-12-13 — Security and remote scans

Desktop and Hub. Older desktop versions keep working with Hub 2.3.1. Migration 017 adds one column. The same limit as 2.3.0: the
desktop app has **not yet been run on a real laptop** ([hardware validation](docs/HARDWARE-VALIDATION.md)).

### Hub
- Links in emails no longer send their token to the server in an address, so it cannot reach a log. Links from older emails do not open any more.
- nginx: own log files for the Hub, without queries.
- The admin API can no longer give, change or switch off a Super Admin.
- A suspended, lost or retired USB can only report its state and hand in finished inspections. Its open activation code expires.
- Limits on new computers per USB, on USB events and on requests per key.
- Hardware pages and API show whether a laptop is online. A return shows its references and the original inspection, and can request the scan.

### Desktop
- When started as administrator, included tools run from a folder only administrators can change. A file planted there before is never used.
- An installer stays locked between its check and its start, so it cannot be swapped.
- An update is checked again after it was copied; when that fails, the old version is put back.
- Connecting to another Hub address needs a technician's authorisation.

### CI
- The Hub tests, a check for vulnerable packages and the nginx log test now run on every change.

## [2.3.0] — 2026-12-13 — New interface for both, touchpad test, Google sign-in and email, hardware history

Desktop and Hub. Desktop 2.2.0 and 2.1.x keep working with Hub 2.3.0. Hub 2.3.0 adds migrations 015 and 016 (new tables only).

### Desktop
Started, and every screen opened in light and dark, on a Windows test machine without a touchpad, battery or camera. **Not yet run
on a real laptop.** See docs/TOUCHPAD-TESTING.md and docs/TEST-QC.md for what has to be checked by hand.

**Screens**
- Permanent sidebar with the work of the session, tools, USB & Sync, theme and About. It can show icons only, does so by
  itself on narrow windows, and remembers the choice. *Detect specs*, *Wi-Fi* and *About* are reachable from every session;
  *Detect specs* and *Wi-Fi* now need an activated USB and an open session.
- The full specification is open by default on every work screen, for everyone. A missing value reads "Not available".
  Serial number and the whole list can be copied.
- One design for all screens, light and dark: readable text sizes, visible keyboard focus, every state as mark and word.
- **Rescan** now really reads the hardware again, and **Export** writes a CSV or JSON file. Neither did before.
- Changing the theme keeps the open screen and the checklist answers; leaving a checklist with answers asks first.

**Tests**
- New touchpad test: it finds out which touchpad is built in, offers only the checks it supports, and counts only input
  that came from the touchpad. A missing touchpad or an unsupported gesture is never a failure.
- Keyboard and hotkey tests receive every key first, so Space or Enter can no longer press PASS or FAIL. PASS with keys
  that were not pressed asks for confirmation. The Software keyboard test uses the same panel; before, it suggested PASS
  after ten keys.
- Display and colour tests ask for confirmation when PASS is chosen before all patterns were shown.
- Software display test: values Windows does not report read "Not available" instead of "60 Hz" and "OK".
- **WARNING** and **COULD NOT CHECK** are saved and shown; before, saving them failed. The older sync interface does not
  know them, so it receives NOT TESTED with a note that starts with the real result.
- Unreadable battery, drive or memory data is shown as not available, no longer as an error of the laptop. The scoring
  rules for battery and SSD are unchanged.
- Fixed: *Detect specs* failed when a laptop reported no model number.

**Hardware information**
- More is read: CPU cache, memory part numbers and slots, each drive with firmware, wear and read/write totals, battery
  maker and voltage, displays, network, camera, audio and USB controllers, touchpad and keyboard ids, drivers, antivirus,
  installed programs (name, version, publisher). No files, browsing data, passwords, product keys or account names.
- Every value has a status: collected, not available, not exposed, unsupported, permission denied, error or stale.
- A part that could not be read is no longer reported as removed or replaced.
- Every snapshot is kept on the USB and sent to the Hub after the inspections. It is marked as sent only when the Hub
  confirms the same checksum. With an older Hub it waits without an error. *USB & Sync* shows what is waiting.
- An administrator can ask for a new hardware scan. It runs only while the app is open and activated, waits for an open
  test, and shows who asked. It can start nothing except this scan.

**Tests of the code**
- New unit tests for snapshots, overview, touchpad rules, resource keys, text size and contrast; a Windows check in CI
  that opens every screen in light and dark and saves pictures and another that starts the real program.

### Hub: interface
- Permanent sidebar (icons only if wanted, a drawer on phones), light and dark theme, one compact style for every page.
- **Overview** shows what needs attention, system status, inspections per day and the latest inspections, next to the same figures as before.
- Inspection history and Audit search **all** records with pages; they used to stop silently at the newest 500. Inspection history can be
  filtered by date and result. CSV export for both, and for every longer table.
- Times are shown in the reporting time zone instead of UTC. Stored codes are shown as words, with the code in the tooltip.
- Actions that stop something ask first; a form is sent only once.
- Fixed: System health always said "last sync never".

### Hub: sign-in and email
- Sign in with an email address or user ID, **Continue with Google**, forgotten password, invitations, confirmed email addresses, signed-in devices.
- Google and email are off until the server has their settings ([AUTHENTICATION-SETUP.md](docs/AUTHENTICATION-SETUP.md)). Existing accounts, passwords
  and roles are unchanged.

### Security
- Only a Super Admin can give or change the Super Admin role. Before, every administrator could, also for themselves.
- A sign-in lock that has ended starts a new count; before, one wrong password renewed it.

### Hardware history
- Every laptop gets a history of hardware scans. Changes between scans are listed for review, with how certain they are. A value that could not
  be read is never reported as a missing or faulty part.
- Ask for a new scan from the Hub; it runs when the desktop app is open on that laptop.
- Customer returns: original hardware against hardware now, with findings written by a person.
- API for ITMS with its own revocable keys ([HARDWARE-HISTORY.md](docs/HARDWARE-HISTORY.md)).

## [2.2.0] — 2026-12-06 — Automatic employee IDs, shared USBs, automatic sync, reorganised Hub

Desktop and Hub. Requires Hub 2.2.0 for the generated employee IDs; desktop 2.1.1 keeps working with Hub 2.2.0.

### Employees (Hub, database)
- The Hub **generates employee IDs** `BBE-0001`, `BBE-0002`, … from a database sequence (migration 014): no ID is
  typed, simultaneous registrations never share an ID, an ID already used by hand is skipped, and uniqueness stays
  enforced by the database. The confirmation shows the new ID. Existing employees keep their IDs; the internal
  reference never changes and the ID is read-only when editing. The registration form has name, role, status and
  departments only.

### USBs (Hub)
- A USB is a **shared operational device**: "Assigned to" is gone from registration (the API ignores it), and the
  home department is an optional choice from the Hub's departments. Assignments recorded earlier are kept and shown
  as historical. Nothing ever restricted a USB to an employee; each inspection records who performed it.
- **"Last sync" was wrong**: it changed only when an inspection was uploaded, so a USB that synced without new
  inspections showed "never". Every successful sync now sets it; migration 014 fills it from the sync log.

### Synchronisation (desktop)
- Every automatic pass (start-up, after each saved inspection, network return, every 15 minutes) now also checks the
  update metadata, so a newer approved version is shown as **Update x.y.z available** within 15 minutes (it was an
  hourly check). Installing stays separate, SHA-256-verified and refused during an inspection.
- The status bar says **Synced HH:mm** or **Offline / Hub not reachable: using the saved configuration**.
- Finish inspection explains an empty employee list (no employees in the Hub yet, or nobody matches the search).

### Hub pages
- Grouped navigation (Monitor · People & devices · Configuration · Data & system) that wraps instead of running off
  the screen, with the current page highlighted and a **Menu** button on narrow windows (CSS only; no scripts).
- Every table scrolls inside its own box; the page never scrolls sideways.
- Breadcrumb and a short description on every page; consistent buttons, status badges, notices and empty states;
  required fields marked, optional ones labelled; inline validation styling. Light and Dark checked for contrast.

### Tests
- Server: RegistrationAndLayoutTests (14) and AutomaticSyncTests (11).

## [2.1.2] — 2026-12-06 — Hub: the site root opens the Hub

Hub-only fix. The desktop application is unchanged: **desktop 2.1.1 remains the current EXE**.

### Fixed (Hub)
- `https://inspection.neksdev.tech/` returned HTTP 404 because the application mapped no route for `/`. It now
  redirects to `/dashboard`, which shows the overview when signed in or redirects to the sign-in page.
  Authentication, Host validation, HTTPS and API security are unchanged. Test: `SiteRoot_OpensTheHub_ThroughSignIn`.

## [2.1.1] — 2026-12-06 — Security and data-model review fixes, verified backups, one architecture document

Supersedes 2.1.0. Desktop 1.8.0 and 2.0.0 remain unusable for activation; use 2.1.1.

### Security (Hub)
- A suspended, lost, retired or identity-held USB, or one on an unapproved computer, is now also refused on the
  older `/v1` API (it could get around the `/v2` checks).
- Wi-Fi passwords are sent only to registered USBs and admin keys.
- Adding events to, or re-queuing ITMS for, an inspection requires being the USB that made it.
- A value reported by the USB (app version) is HTML-encoded on the USB page.
- HSTS is sent behind the Cloudflare Tunnel; the theme cookie is Secure there.
- Administrator passwords: PBKDF2 600,000 iterations; older hashes upgrade at the next sign-in.
- `restore.sh` validates the database name and refuses to overwrite while the Hub runs; real env files are ignored
  by git. The repo's nginx site config allows only the local tunnel (not yet applied on the server).

### Fixed
- Allowed skips were recorded as INCOMPLETE when a department's display name differed from its code (test settings
  were looked up by name). Checklist results now carry the department code, and the configuration version sealed
  is the one the employee saw.
- One refused record (for example made on another USB) no longer blocks the whole USB from syncing.
- Uploads back off after failures (1, 2, 4 … 30 minutes; daily for refusals) instead of being re-sent every pass.
- A finished inspection that could not be written to the USB can be written again (same inspection id); the screen
  said "save again" but that was impossible.
- Departments disabled in the Hub leave the start screen after the next sync, and work cannot be finished under them.
- Updates and undo are refused while an inspection screen is open.
- Removed the legacy Home screen: *Start* on the activation screen could open it, a path around activation.
- USB & Sync tabs follow the Light/Dark palette.

### Added
- Migration 013 (additive): inspections store the department code, test-definition SHA-256, mismatch reason and
  configuration version as columns (backfilled from the sealed records).
- Overview totals for departmental checklists, General Testing and Departmental Work.
- Tests: activation failure modes and a source rule that keeps the 2.0 activation defect from returning; security
  review regressions; upload backoff; refusal isolation; department-code lookup; new columns.

### Operations
- The nightly Hub backup had never run (root-owned log file, so cron could not write it); fixed on the server and
  verified. A production backup was restored into a scratch database and matched the live database in all 43 tables.

### Documentation
- `docs/ARCHITECTURE.md` rewritten as the single authoritative description; `docs/README.md` index;
  `REQUIREMENTS_MATRIX.md`, `DISASTER_RECOVERY.md`; SECURITY, INSTALLATION and TROUBLESHOOTING rewritten; older
  documents marked historical or as subsystem references.

## [2.1.0] — 2026-12-06 — Activation fix, Hub operations views, UI verification

### Fixed
- **Critical: activation from the desktop failed** with "The calling thread cannot access this object because a
  different thread owns it" (since 1.8.0): the code and address were read from the text boxes on a worker thread, so
  the Hub was never contacted. Found by activating the real EXE against a local test Hub; failures are now logged.
- The hardware/software/QC lifecycle panel could be drawn twice (re-entrant refresh).
- RAM: the screen no longer invents a "DDR" type or calls memory "Healthy" from capacity alone; rated and operating
  speeds are shown separately with their source and time ("Unknown (not reported)" when Windows gives nothing).
- Scrollbars follow the theme (they stayed light grey in Dark mode); a live theme switch is logged.
- Accessibility: sidebar buttons, employee rows in *Who performed this inspection?* and checklist comment boxes have
  names for screen readers; comment boxes show whether a comment is required, required on fail or optional.
- USB & Sync shows the last backup in local time, and "Remote settings" / "Test configuration" versions clearly.

### Added (Hub)
- **Needs attention** on the Overview: backups waiting over a day, refused uploads (7 days), identity holds, low USB
  storage, computers waiting for approval — all from stored records.
- Refused uploads are recorded per USB (`UPLOAD_REJECTED`, error code only).
- **System health** page: Hub version, uptime, database and migrations, last server backup and its checksum, key
  directory, active USBs, refused uploads (24 h), ITMS relay state, HTTPS. No secret values.
- **Restore an earlier checklist/test-configuration version** (published as a new version; history kept; audited).

### Security
- Technician-code redemption is limited to 5 wrong codes per USB per 15 minutes (HTTP 429 after that).

## [2.0.0] — 2026-12-06 — Website-centric administration, portable USBs, General Testing and Departmental Work

### Changed
- **The bbtech Inspection Hub is the only administration system.** The desktop Settings window, the USB admin PIN,
  local employee/department/Wi-Fi management and manual Hub address/API key entry were removed. Activation needs
  only the one-time code (a test Hub address is under *Advanced*).
- **Portable USBs:** a registered USB works on any compatible computer; every computer is recorded in Hub →
  Activations and can be revoked. Binding USBs to approved computers is an optional policy
  (`activation.require_computer_approval`, now off by default; migration 012 switches an existing `true` off).
  Offline use on another computer is allowed unless binding is on; a copied stick still never inherits authorization.
- **Start screen:** two categories, **General Testing** (Hardware Inspection, Software/QC Inspection; open to
  everyone, no department mismatch) and **Departmental Work** (one card per Hub department). Four cards per row,
  rounded icon tiles, a blue outline on the selected card. Every employee may do any work; the department is context.
- **Finish Inspection:** the mismatch message is the owner's wording; General Testing records the performer without
  a department check; records carry `work_category` and the employee's permanent reference (`employee_ref`).
- **Themes:** Light = white, Dark = black with BBTECH navy/blue accents, on desktop and Hub; the desktop applies a
  change immediately. Primary buttons are brand blue; inputs follow the theme.
- The desktop menu is hidden by default (≡ shows it) and lists only the chosen work's screens.
- Employee ID can be edited in the Hub (`users.employee_number`); history follows the permanent reference.

### Added
- **Departmental checklists** (workflow CHECKLIST): tasks with instructions, expected result, mandatory/optional,
  Not applicable, evidence rules and order, published from Hub → Departments → Checklist; a checklist runner on the
  desktop seals inspections in mode `CHECKLIST`.
- **Hub pages:** General Testing configuration, department checklist editor, Inspection history (filters),
  employee history, Server backups, Wi-Fi networks, USB storage, technician codes on the USB page, Light/Dark/System
  theme, settings explanations; analytics split General vs Departmental and by the performer's registered department;
  the inspection page shows work category, performer, performer's department and the acknowledgement.
- **Technician codes** (Hub → USB → Create technician code): one use, that USB only, 30 minutes; unlocks protected
  desktop operations (format preparation, recovery, update install/undo, local audit log, record deletion) for 15 minutes.
- **Hub-managed Wi-Fi:** encrypted at rest (ASP.NET Core Data Protection, `Hub:KeyDirectory`), delivered with a
  SHA-256, stored on the USB only in its encrypted settings.
- An installed copy of the EXE uses a plugged-in enrolled BBTECH USB's data folder.
- API: `POST /v2/usb/admin-authorization`, `GET /v2/wifi-networks`, `POST /v2/admin/usb/{id}/technician-code`,
  `POST /v2/admin/departments/{code}/tasks`, `POST /v2/admin/wifi-networks`; heartbeat adds
  `computer_approval_required` and `wifi_sha256`.
- Migration 012 (`portability_and_work`): CHECKLIST workflow and mode, `inspections.work_category` and
  `operator_employee_ref`, `users.employee_number`, technician code purpose, `wifi_networks`.
- Tests: end-to-end acceptance scenario (enroll once, Laptop A offline/online, Laptop B without duplicates, employee
  edit, new task, Wi-Fi, technician code, revocation), Hub page/navigation/theme tests, Core tests for checklists,
  work categories, Wi-Fi and portability.

### Removed
- `SettingsWindow` (admin PIN gate, local Departments & employees, Audit Logs, Wi-Fi, Security, ITMS, Hub server pages).

## [1.8.0] — 2026-12-05 — Hub-only registration, activation, attribution at Finish

### Changed
- **Start asks only for the department** ("Choose your department"). No employee name, ID, PIN, password or
  registration at start; the session is the department with its workflow's permissions only.
- **Finish Inspection asks "Who performed this inspection?"** from the employee list the administrator registered
  in the bbtech Inspection Hub. A department mismatch offers Go Back / Proceed Anyway; proceeding is stored as an
  acknowledged override. After saving, the app returns to department selection.
- Records store the inspection department (id and name), the performer (id and name), the performer's registered
  departments, the mismatch flag, the override and the attribution time (`identity_assurance = selected_at_finish`);
  older records are unchanged. The Hub keeps department and operator analytics separate.
- Employees and departments can no longer be created on the desktop; Settings shows the Hub's list read-only.
  The operator selection screen and the unused test view were removed.

### Added
- Administrator-controlled activation: activation screen with a one-time code; every Hub call requires a computer
  activated for that USB (approval in Hub → Activations, revocation, optional computer limit); offline allowance
  per administrator policy for the confirmed computer and stick only; minimum app version.
- Layered identity: hashed computer id (SMBIOS UUID, board serial, MachineGuid); USB evidence (manufacturer,
  product, hardware and volume serials); a credential used from a different stick is held until an administrator
  accepts it, so copying the app to another stick does not carry its authorization.
- Hub: Departments page (workflow per department), Employees edit / disable / department checkboxes, Activations
  page, per-USB computers, hardware evidence, identity hold and admin PIN reset codes; migration 011.
- Status bar: Activated, USB recognized, Internet, Hub connected, Config up to date, Backup pending / completed,
  Update available, USB authorization problem.
- Automatic sync when the network returns; employee list delivered with a hash and refused if it does not match.
- Backup states: Pending, Uploading, Backup confirmed, Retry required, Integrity failure, Server rejected.
- Admin PIN: lockout escalates (1 min, 5 min, 30 min, 2 h) and survives restarts; first PIN only during activation;
  reset with a one-time Hub code; PIN events reported to the Hub; formatting preparation needs the PIN.

### Tests
- Server: `ActivationAndDirectoryTests` (8). Client: `DepartmentWorkflowAndActivationTests` (15).

## [1.6.0] — 2026-11-25 — ITMS traceability gap audit

### Fixed
- NVMe raw health log was never read: the request used the wrong buffer layout (offset 12 instead of 8) **and** the
  wrong protocol type (1 = SCSI instead of 3 = NVMe). Verified on a real ThinkPad: all 17 health-log values are read,
  even as a standard user. An unavailable log states why (ADMIN_REQUIRED only for access denied,
  NOT_SUPPORTED_BY_DRIVER otherwise).
- The Storage test can no longer be passed by hand while SSD health is unmeasured or a measured internal drive is
  CRITICAL/FAILED.
- Every UNKNOWN value carries a reason (NOT_REPORTED, NO_UNIQUE_ID, NOT_CONNECTED, ...); raw drive values carry units.
- SATA SMART stored "0 reallocated sectors" when the drive did not report the attribute. Only reported attributes are
  stored now, each raw, plus pending/uncorrectable sectors, power cycles and LBAs read/written.
- Microsoft 365 (subscription) Office was shown as "Not Activated": now UNKNOWN with the reason; no false FAIL recorded.
- CPU "max clock" was the base clock: now `base_clock_mhz`; turbo maximum UNKNOWN (not exposed).
- Snapshot evidence is now covered by the USB integrity tag and the server content hash.
- An inactive built-in panel (docked, lid closed) is UNKNOWN with a reason and never counts as a hardware change.
- Windows' virtual storage controllers are no longer listed as laptop drivers.

### Added
- Every inventory value carries unit, source, confidence (DETECTED / MEASURED / CALCULATED / VERIFIED / MANUAL /
  UNKNOWN), the formula for calculated values and the reason for unknown ones (ADMIN_REQUIRED, NOT_EXPOSED_BY_HARDWARE,
  NOT_PRESENT, ...).
- `StorageHealthRules`: the only place the SSD health word is decided, from raw values with documented thresholds;
  derived remaining life kept separate from the drive's own percentage used.
- CPU family/model/stepping, battery health with two decimals and its formula, display connection type,
  audio playback vs recording, USB controllers (separate from physical port tests), network PHYSICAL / EXTERNAL / VIRTUAL,
  chipset drivers, TPM details UNKNOWN with ADMIN_REQUIRED.
- Snapshots at Hardware handover, Software handover, QC start, QC decision and the final check (all kept).
- Hardware changes as component / old / new / reason; a change after QC PASS cancels the PASS until QC verifies again.
- READY FOR DELIVERY requires a hardware re-check after QC PASS.
- ITMS payload `bbtech_traceability` v2 with the requested section tree, snapshot history and QC-PASS-vs-current
  hardware comparison; `traceability_sha256` sent and checked against the ITMS receipt (VERIFIED / UNCONFIRMED /
  MISMATCH, mismatch = not delivered).
- ITMS contract 1.1 §3.4 (ITMS stores the record and returns its own SHA-256), with an integration test over real HTTP.
- Real-hardware harnesses (`RealHardwarePipelineTests`, server `RealLaptopSnapshot_…`).
- `docs/TRACEABILITY-GAP-REPORT.md` with real-hardware vs unit-test verification.

## [1.5.0] — 2026-11-25 — Laptop lifecycle, QC traceability and complete device data

### Added
- **Laptop lifecycle** (one engine for the tool and the server, `LaptopLifecycle`): RECEIVED → Hardware
  (fail → repair → retest) → READY_FOR_SOFTWARE → Software → READY_FOR_QC → QC → READY_FOR_ECOMMERCE →
  final delivery check → READY_FOR_DELIVERY / HOLD. QC can return a laptop to Hardware or Software (rework loop);
  the status is always recomputed from the full, never-overwritten history.
- **Stage order enforced** in the service layer and on the server: Software needs the Hardware handover, QC needs
  both, handovers need the stage complete, QC PASS needs everything, the delivery check needs QC PASS.
- **Screens:** stage strip on every department screen (who, when, returned-by-QC reason), "Send to Software" /
  "Send to QC", Windows installation card (start / verify from Windows' own install date), QC screen answers
  READY / NOT READY first and lists items that were repaired earlier, QC FAIL returns the laptop to the right
  department, final delivery check card (with ITMS order reference), laptop **History** timeline.
- **Repairs** are recorded between a FAIL and its retest, so a laptop never looks "always perfect".
- **QC checklist** extended (mouse, microphone, Bluetooth, storage, Windows, software, activation, accessories,
  overall) and the **delivery checklist**, both configuration (server test definitions).
- **Technical evidence:** `TechnicalInventory` with source and confidence for every value: identity, BIOS, chassis,
  baseboard, CPU, each RAM module (part/serial/type/rated + configured speed), each drive with the **raw NVMe health
  log / ATA SMART values**, battery capacities (health = full ÷ design), GPU, EDID display, network adapters, audio,
  camera, Bluetooth, TPM, boot mode, Secure Boot, Windows, Office. Missing values are UNKNOWN, never invented.
  Stored as history; a replaced part creates a "Hardware changed" event. **Details** window for QC.
- **ITMS payload** carries `bbtech_traceability`: identity, lifecycle, inventory with raw values, every result with
  operator and time, repairs, hardware changes, QC and delivery decisions.
- **History survives a Windows reinstall:** stable device id from the hardware identity, encrypted per-laptop copy
  on the USB, restore from the USB or the server.
- **Server:** migration 004 (lifecycle status per device, `lifecycle_events` with from/to/who/why, `device_snapshots`
  as JSONB), server-side lifecycle rules, `/devices/{id}/history | timeline | snapshot`, readiness from the lifecycle,
  management report `/admin/reports/lifecycle`.
- Audit actions: HARDWARE_TEST/FAIL/RETEST/PASS/REPAIR/HANDOVER, SOFTWARE_STARTED, WINDOWS_INSTALLED,
  ACTIVATION_CHECK, SOFTWARE_PASS, QC_ITEM_CHECKED, QC_FAIL, QC_REWORK, QC_PASS, FINAL_QC_*, DEVICE_SNAPSHOT,
  HARDWARE_CHANGED.

### Fixed
- Windows activation was looked up with a wrong licensing application id, so "activated" could never be confirmed
  from the Microsoft licensing service.
- Driver check counted switched-off paired Bluetooth accessories as laptop driver problems.
- USB docks (DisplayLink) were reported as the laptop's GPU / network adapter.
- Virtualization showed "not supported" while a hypervisor (WSL2/Docker) was running.

## [1.4.0] — 2026-11-25 — Central server, managed software, configurable QC rules

### Added
- **BBTech server** (`server/`): ASP.NET Core 8 API + PostgreSQL schema (users, departments, roles, permissions,
  workstations, devices, test results, QC decisions, audit logs, sync batches/records, software packages,
  installers, laptop models, test definitions, configuration). Append-only guards in the database (audit, QC
  decisions, immutable results). Per-workstation API keys (hash only), admin endpoints need an admin key and an
  admin user from the database. Docker Compose, Dockerfile, migrations, bootstrap commands, 23 tests.
- **Server authority:** every uploaded record is re-authorized with server data; a QC PASS is accepted only when the
  server's own latest results satisfy every required test. Rejected records stay on the USB with the reason.
- **Master configuration** from the server (operators, test definitions, approved packages, laptop models), cached
  encrypted on the USB for offline use; server operators replace the USB list (sessions of removed users end).
- **Hardware:** Mouse and Headphone cards. **Software:** Drivers (problem devices, missing graphics driver: no Device
  Manager needed), Audio, Microphone and Camera checks (reusing the existing panels).
- **Configurable QC rules:** required/optional tests per department; SKIPPED counts only where skipping is allowed
  (e.g. no headphone jack); Windows activation required, Office activation optional by default.
- **Managed installation:** approved packages only (online bootstrapper or offline package), fixed validated
  arguments, HTTPS download, SHA-256 and/or exact Authenticode publisher, elevation only when required, exit code +
  post-install detection, recorded as a Software result and audited.
- **ITMS:** every send path requires QC PASS; when the server is reachable the tool syncs first and requires the
  server to report the laptop READY.
- Settings → **BBTech Server** tab (address, key, test connection, refresh configuration, sync now, queue status).
- Audit events: SESSION_STARTED, TEST_EXECUTED, TEST_RESULT_RECORDED, QC_STARTED, QC_RESULT_RECORDED,
  QC_DECISION_CREATED, SOFTWARE_INSTALLED, USER_CHANGED, ITMS_SUBMISSION (plus the existing ones).

### Fixed
- Authenticode publisher check matched substrings ("Microsoft Corporation Fake Ltd"); now exact O= and CN=.
- `RetryAsync` / `SendAsync` could send to ITMS without QC PASS.
- Activation: a run longer than 60 s was reported as an error; the license status afterwards decides the result.

## [1.3.0] — 2026-11-25 — Department workflow, QC gate and production hardening

### Added
- **Operator profiles:** operators pick their name once, and the choice is kept for 1 hour on this workstation. Operators with
  several departments choose from their own departments only. Administrator profiles require the admin PIN.
- **Hardware, Software and QC dashboards** with per-test history (each run is a new record; the latest counts).
- **QC is the final gate:** QC sees the latest Hardware and Software results for the laptop: who ran each test, when, and what is
  missing or failed. QC PASS is only possible when every required Hardware, Software and QC checklist item
  passed. QC FAIL can always be recorded. The decision stores a snapshot of what QC saw and cannot be deleted.
- **ITMS:** a laptop can be sent to ITMS only when its latest final QC decision is PASS.
- **Audit log:** operator selection, admin unlocks, test results, QC decisions, deletions, installs, activation
  and sync are recorded in a hash-chained log with keyed integrity tags, so edits and removals are detectable.
- **USB sync queue** for the central BBTech API. It has a separate setting from ITMS and stays disabled until configured.
- Windows and Office activation status checks (Microsoft WMI licensing classes), recorded as Software results.

### Security fixes
- Settings (users, permissions, Wi-Fi passwords, ITMS key) now always require the admin PIN.
- Permission checks fail closed: with no signed-in operator, no result is recorded, nothing is installed and nothing is activated.
- Results are never attributed to a fallback name ("Technician", or the first operator in the list).
- The workstation session file is signed. A forged or edited file is ignored. Sessions never exceed 1 hour.
- Installers run only from the approved USB folder, and only with a matching SHA-256 or a valid Microsoft
  Authenticode signature. The user's Downloads folder is no longer searched. Product keys are format-checked.

### Data safety fixes
- A damaged audit log or sync queue is set aside and the last good copy is restored, instead of being overwritten.
- USB records are removed only after the server returns a receipt that names them. Records interrupted by a crash
  or restart are queued again. An empty or unreadable server answer never counts as success.
- Dashboards show why results cannot be saved (identity conflict, no identifiers, store unavailable) instead of
  silently discarding them.

### Release
- There is one release location (`dist\release`). The build fails instead of leaving an old EXE in place, removes stale
  copies, and stamps the commit into the EXE (with `-dirty` for builds from uncommitted changes).

## [1.2.0] — 2026-11-07

### Added & Optimized
- **Mandatory UTF-8 JSON QR Format:** Single-standard uncompressed UTF-8 JSON QR code schema (`schema_version: "1.0"`) eliminating legacy compression friction with handheld and 2D hardware barcode scanners.
- **Enhanced QR Screen Readability:** Switched to `EccLevel.L` (7% redundancy) to lower QR matrix version from Version 14 to Version 10/11, enlarging individual code modules on screen by ~35%.
- **Crisp Pixel Rendering:** Enabled WPF `RenderOptions.SetEdgeMode(Aliased)` and `BitmapScalingMode.NearestNeighbor` across a 440×440px viewport to eliminate sub-pixel antialiasing and blur during screen scanning.
- **SSD Health Engine & Percentage Scoring:** Fully integrated SSD wear percentages and health status parsing across NVMe, SATA, and eMMC drives.
- **Hardware Elevation Helper:** Streamlined admin privilege elevation on startup to guarantee raw access to storage controllers and WMI diagnostics.

## [1.1.0] — 2026-10-29

### Added
- **Direct ITMS Submission Dialog:** Native `HttpItmsConnector` with retry idempotency and offline queue fallback.
- **QC Diagnostics Integration:** Comprehensive diagnostic test suites bundled into payload schema.

## [1.0.0] — 2026-10-09

### 2026-10-05

#### Fixed

- **Operators:** renaming or reactivating an operator can no longer create two active operators with the same name.
- **Admin PIN:** only ASCII digits are accepted (`char.IsDigit` also allowed Bengali, Arabic-Indic and full-width digits). A damaged salt or hash now fails verification instead of throwing.
- **Locale independence:** the DETECT CSV timestamp, DETECT export file names, log timestamps and on-screen dates no longer depend on the Windows region (for example the Thai Buddhist calendar produced year 2569).
- **Wi-Fi:**
  - WPA3-Personal networks reject 64-digit hex keys, which SAE does not support.
  - A malformed SSID hex no longer hides the rest of an installed profile.
  - Saving an unchanged network keeps its version, so laptops are not re-provisioned.
  - Native WLAN API exceptions and a stopped WLAN service are reported as friendly failures instead of crashing.
- **QC store:**
  - Validates test status labels, overall results, Wi-Fi records and null ids before writing.
  - Refuses to create a duplicate device record for a known laptop.
  - Reports unknown devices clearly.
  - Reads the journal even when its incomplete tail cannot be cut off.
- **Detection:** first-generation Intel names with a letter before the number ("Core i7 CPU Q 720", "X 920") now get "1st Gen".
- **Reports:**
  - History rows tolerate missing results and duplicate selections.
  - `DateTimeOffset` values are written as ISO 8601.
- **Other:**
  - A failed atomic write no longer leaves a `.tmp` file.
  - `EnvelopeCrypto.Encrypt(null)` throws `ArgumentNullException`.
  - `TestItem.CompletedAt` notifies only on change.

#### Security

- CSV exports neutralise cells that Excel would run as formulas (`=`, `+`, `-`, `@`, tab, CR).

#### Performance

- The test catalog is built once instead of by reflection on every lookup.

#### Tests and tooling

- The unit tests grew from 224 to 587 cases (358 methods). New suites: journal, key vault, crypto, settings store, operator rules, Wi-Fi XML and provisioning, report formats, CSV, history reports, identity rules, parser edge cases, CPU and model naming, test models.
- Added `.gitattributes` (LF normalisation), `.editorconfig` and a GitHub Actions workflow that runs the tests and builds the app.

### Added (2026-10-04)

- **Portable WPF application** (.NET Framework 4.7.2) delivered as one EXE, with the third-party tools embedded and extracted to `%TEMP%` on demand.
- **DETECT:** Brand, Model, Model Number (manufacturer-aware parsing), CPU family, CPU generation, RAM, Storage (multiple drives), Battery Health (BatteryInfoView with WMI and `powercfg` fallbacks), serial number, system UUID, motherboard serial.
- **QC history in DETECT:** automatic lookup of the laptop's local history, showing "QC Inspection Found ✓", "No QC inspection found for this device." or an identity-conflict warning.
- **TEST / QC:**
  - 12 hardware test panels: Display, Sound, Keyboard, Battery, Touchpad, Camera, Microphone, Headphone, USB, Wi-Fi, Bluetooth, Storage.
  - The NOT TESTED / TESTING / PASS / FAIL / SKIPPED states and the PASS / FAIL / INCOMPLETE overall result.
- **Test modes:** REQUIRED (Display, Sound, Keyboard, Battery mandatory, plus "+ Add Tests") and ALL TESTS (every test, including future ones).
- **Inspection lifecycle:**
  - Each result is saved immediately.
  - Complete Inspection makes the inspection immutable; Start over closes it as abandoned.
  - Unfinished inspections are offered for resume after an interruption.
- **Encrypted local store** in `C:\ProgramData\BBTech\LaptopTool\`: an append-only journal with crash-tail repair and skipping of damaged records.
- **Device identity:** placeholder filtering, hashed identifiers, hardware fingerprint, conflict detection.
- **Operators:** admin-managed list (add, edit, deactivate), selected once per USB session, with a name/role snapshot on every inspection.
- **Admin PIN** for Settings: PBKDF2-SHA256, lockout after 5 wrong attempts.
- **Wi-Fi Manager:**
  - Encrypted managed-network list on the USB.
  - Provisioning as native Windows all-user auto-connect profiles, read back and verified.
  - Unchanged profiles are skipped, and a working connected profile is kept.
- **Reports:** CSV and JSON with an identification block, inspection ID, operator, role, test mode and app version; file names `{Brand}_{Model}_{ModelNumber}_{Serial}_{YYYYMMDD}_{STATUS}`.
- **Sound test:** left / right / both tones, frequency sweep, and the BBTech test media playing inside the app (optional; a "BBTech test media is unavailable." message when missing).
- **Windows-native drive counters** (wear, power-on hours, temperature) when Windows provides them. HD Sentinel is optional.
- **Responsive, DPI-aware UI** (PerMonitorV2) with the official BBTech logo, splash screen and multi-resolution icon.
- **ITMS preparation:** `ISyncService`, `IItmsClient` and `SyncRecord` (LOCAL_ONLY), with no network code.

### Security

- QC history is encrypted at rest with AES-256-CBC + HMAC-SHA256. The data key is wrapped by Windows DPAPI (LocalMachine) and by per-identifier hardware recovery locks (PBKDF2-SHA256, 60,000 iterations).
- The USB settings file (operators, PIN hash, Wi-Fi networks) is encrypted and authenticated (tamper-evident).
- Logs strip paths and the Windows user name. Test results, operator names, serial numbers, PIN and Wi-Fi passwords are not logged.
- `Activation.bat` from the BBTech toolkit is excluded; there is no activation or licence-bypass code.

### Fixed (during development)

- Text encoding corruption introduced by editing UTF-8 files with Windows PowerShell 5 (repaired; the editing method was changed).
- The ordering of inspections that start in the same instant (now ordered by start time, then inspection number).
- A locked previous tool extraction now falls back to a fresh folder.
- TEST cannot start a test before the laptop is identified and any resume decision is made.

### Documentation

- README, AUTHORS, CONTRIBUTORS, SECURITY policy, CHANGELOG.
- `docs/`: architecture, development, installation, build, testing, security, data storage, device identity, DETECT, TEST/QC, operators, Wi-Fi, reports, troubleshooting, performance, release, ITMS integration, project ownership, daily development log.
