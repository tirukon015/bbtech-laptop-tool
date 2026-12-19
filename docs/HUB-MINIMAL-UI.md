# Inspection Hub: minimal interface (seven sections)

Branch `feat/hub-minimal-ui`, based on `design/v2.4.0-minimal-ui` (2.4.2). Released and deployed as 2.4.3.

This is a consolidation of the Hub's web pages. No feature, route, API, table, migration or business rule was removed.

## What changed

| Area | Before | After |
|---|---|---|
| Sidebar | 27 links in 5 groups | 7 sections; each section's pages are tabs under the page heading |
| Dashboard | 5 figures + 17 more behind a fold, Needs attention, System status, trend, latest inspections, USB table, laptop status tables | 5 figures, Needs attention, trend. Everything else moved (see mapping) |
| Employee figures | Analytics table grouped by the typed name; employee page counted every revision, capped at 500, no period | New Performance page and employee page: by employee reference, latest revision only, period filter, daily trend, paged |
| Inspection history | Listed every revision with no marker | Lists the current revision (as the Dashboard counts); "Show superseded revisions" lists all; a Rev. column; the CSV has Revision, Current revision and Employee reference columns |
| USB list | No actions; controls only on each USB's page | Row actions Open, Suspend, Mark lost, Retire, Revoke credential (Reactivate when suspended or lost); search; retired hidden unless "Show retired" is ticked |
| USB wording | "Change status" dropdown, "Revoke" on computers | Retire, Revoke credential and Windows eject explained side by side; the computer button reads "Block this computer" |
| Confirmation | Browser prompt (needs scripts) | One confirmation page per lifecycle action, with the consequence and a required reason; works without scripts |

Unchanged: every `/v1`, `/v2`, `/v2/admin` and `/api/v1/hardware` route and its replies; all tables and migrations 001-020; the USB status rules (`UsbRegistry`); upload, receipt and revision rules; test definitions and mandatory flags; QC approver and Final QC rules; audit logging. No USB can be deleted: Retire keeps the record and its inspections.

## Before / after mapping

Every earlier address still works. "Reached from" is the sidebar section, then the tab.

| Earlier menu entry | Address | Reached from |
|---|---|---|
| Overview | `/dashboard` | Dashboard |
| Overview: all figures for the period | (fold on Overview) | Reports › Reports (`/dashboard/reports`, new) |
| Overview: System status | (block on Overview) | System Settings › System health; USB Management › Sync & backup |
| Overview: latest inspections | (block on Overview) | Laptop Inspections › Inspection history |
| Overview: USB devices table | (block on Overview) | USB Management › USB devices |
| Overview: laptops by status, departments | (block on Overview, 2.4.x) | Laptop Inspections › Laptop status |
| Inspection history (+ CSV) | `/dashboard/inspections`, `.csv` | Laptop Inspections › Inspection history |
| Laptop status | `/dashboard/work` | Laptop Inspections › Laptop status |
| Laptops | `/dashboard/list?figure=unique_laptops` | Laptop Inspections › Laptops in period |
| Hardware history | `/dashboard/hardware` | Laptop Inspections › Hardware history |
| Returns | `/dashboard/returns` | Laptop Inspections › Returns |
| Laptop page, inspection page | `/dashboard/laptops/{id}`, `/dashboard/inspections/{id}` | Laptop Inspections (detail pages) |
| QC approvals | `/dashboard/qc-approvals` | Workflow & QC › QC approvals |
| E-commerce Final QC | `/dashboard/final-qc` | Workflow & QC › E-commerce Final QC |
| Change approvals | `/dashboard/changes` | Workflow & QC › Change approvals |
| General Testing (mandatory tests) | `/dashboard/general-testing` | Workflow & QC › General Testing |
| Analytics | `/dashboard/analytics` | Reports › Testing analytics |
| Analytics: by employee | (table) | Employees & Performance › Performance (`/dashboard/performance`, new) |
| Figure lists | `/dashboard/list?figure=...` | Reports (each figure opens its list); Dashboard figures |
| Employees | `/dashboard/employees` | Employees & Performance › Employees |
| Employee history | `/dashboard/employees/{id}/history` | Employees & Performance (from Performance or Employees) |
| Departments, checklists | `/dashboard/departments`, `/checklist` | Employees & Performance › Departments |
| USB devices, USB page | `/dashboard/usbs`, `/dashboard/usbs/{id}` | USB Management › USB devices |
| Activations | `/dashboard/activations` | USB Management › Computers |
| Sync & backup | `/dashboard/sync` | USB Management › Sync & backup |
| Storage & recovery | `/dashboard/recovery` | USB Management › Storage & recovery |
| Settings | `/dashboard/settings` | System Settings › Settings |
| Remote configuration | `/dashboard/config` | System Settings › Remote configuration |
| Wi-Fi | `/dashboard/wifi` | System Settings › Wi-Fi |
| Updates | `/dashboard/updates` | System Settings › Updates |
| ITMS | `/dashboard/itms` | System Settings › ITMS |
| API management | `/dashboard/api` | System Settings › API & Environments (2.5.0) |
| Connected systems | `/dashboard/connections` | System Settings › Connected systems |
| Server backups | `/dashboard/backups` | System Settings › Server backups |
| System health | `/dashboard/health` | System Settings › System health |
| Audit (+ CSV) | `/dashboard/audit`, `.csv` | System Settings › Audit |
| Sign-in accounts | `/dashboard/accounts` | System Settings › Sign-in accounts |
| Sign-in & email | `/dashboard/signin-settings` | System Settings › Sign-in & email |
| My account | `/dashboard/account` | System Settings › My account; the name at the foot of the sidebar |

New addresses: `/dashboard/performance`, `/dashboard/reports`, `/dashboard/usbs/{id}/action?do=suspend|lost|retire|activate|revoke` (a confirmation page; it posts to the existing `/status` and `/revoke` routes).

## How employee performance is counted

- Latest revision of each inspection in the period, by completion time in the reporting time zone: the same rule as the Dashboard. The rows of the Performance page add up to the Dashboard's total inspections.
- Each inspection belongs to one employee: the employee reference sealed in the record, or, for older records without one, the sealed employee ID matched to a user id or employee number.
- The name shown is the employee's current name. A renamed employee stays one row; a new employee who takes an old name is a separate row.
- Inspections that name no employee the Hub knows are listed as "Not linked to an employee", never dropped.
- The employee is the one chosen at Finish on a shared USB. It is not a separate sign-in.

The admin API `GET /v2/admin/analytics` is unchanged and still groups `operators` by name, as its contract says.

## The three USB operations

| Operation | Effect | Reversible |
|---|---|---|
| Retire (remove from use) | Status RETIRED: never syncs or enrolls again. Record, history and inspections kept; hidden from the list unless Show retired is ticked | No |
| Revoke credential | New credential generation: the key on the stick stops working. Status unchanged | Yes, with a new enrollment code |
| Suspend / Mark lost | Uploads refused (Lost also disables the key) | Yes (Reactivate) |
| Eject from Windows | Done on the laptop after syncing: Windows "Safely Remove Hardware / Eject". Nothing changes in the Hub | n/a |

## Test report (2026-12-19)

Hub test suite (`server/BBTech.Api.Tests`, real API against a throw-away PostgreSQL 17 database):

| Run | Result |
|---|---|
| Before any change (2.4.2) | 222 passed, 0 failed |
| After the redesign | 229 passed, 0 failed (222 earlier + 7 new) |

One earlier test was edited: `EveryAdministrationPage_Opens_WithGroupedNavigation_InEachTheme` asserted the five old group names; it now asserts the seven sections and also opens the two new pages. No other earlier test was changed.

New tests (`HubMinimalUiTests.cs`):

| Check asked for | Test |
|---|---|
| All existing routes | `EveryEarlierPage_StillOpens_AndIsReachableFromItsSection`: all 30 earlier pages open and each is in the sidebar or a section's tabs; `TheSidebar_HasExactlyTheSevenSections_InOrder` |
| Dashboard content | `TheDashboard_ShowsFiveFigures_Alerts_AndTheTrend_AndNothingElse` |
| USB lifecycle | `UsbLifecycle_IsReachableFromTheList_Confirmed_Audited_AndRetiredUsbsAreKeptButHidden`: suspend (upload refused), reactivate, revoke (key refused, status kept, generation 2), lost, retire (hidden, shown on request, cannot be reactivated, row and inspection kept) |
| Employee performance | `EmployeePerformance_CountsByEmployeeReference_AndLatestRevisionOnly`: correction not counted twice, rename, reused name, older record matched by employee number, unknown employee, total equals the Dashboard |
| Revision traceability | `InspectionHistory_ListsCurrentRevisions_AndKeepsEveryRevisionTraceable` |
| API compatibility | No line of any `/v1`, `/v2`, `/v2/admin` or `/api/v1/hardware` route changed (`git diff`); the earlier API suites pass unchanged (`PlatformApiTests`, `ApiTests`, `LifecycleApiTests`, `HardwareTests`, `ItmsRelayTests`, `ItmsPermissionTests`, `UsbSyncEndToEndTests`, `PlatformEndToEndTests`) |
| Audit history | The lifecycle test checks `usb_events` and `audit_logs` rows for every action, with the reason; the audit page lists them |
| Mandatory inspection | `MandatoryTests_AreUnchanged_AndStillManagedFromTheHub`; `src/` (the Laptop Tool, gates and definitions) and `Migrations/` have no change; `DepartmentStatusTests`, `LaptopWorkTests`, `LifecycleApiTests` pass unchanged |

Browser check (headless Chromium against a local Hub on an empty database): 13 pages at 1366 px and 390 px wide. No script errors and no sideways page scrolling. Light and dark themes looked at.

Not tested:

- The Laptop Tool's own tests were not run: no file under `src/` changed.
- Real production data. Figures were verified on test records only.
- Screen readers and browsers other than Chromium.

## Known limits

- On a phone the USB table scrolls sideways inside its box; the actions are also on each USB's page.
- Employee attribution for records sealed before employee references existed depends on the sealed employee ID still matching a user id or employee number.
