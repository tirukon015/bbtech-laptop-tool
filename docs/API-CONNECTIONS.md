# API Connections: ITMS websites and USBs (2.12.0, updated for 2.15.0)

> Since 2.15.2 only a Super Admin sees ITMS API Connections. For every other administrator it is not in the menu and the
> pages answer "Page not found".

This is the current description. It replaces `API-ENVIRONMENTS.md` (2.5.0) and the connection chapters of
`INTEGRATIONS.md` (2.9.0), whose screens no longer exist.

## The rule

- The Inspection Hub knows one or more **ITMS websites**. Each is an **API connection**: a name, an environment, the
  website's address and that website's API key.
- Each USB sends laptops to **exactly one** of them. A Super Admin chooses it when the USB is activated and can
  change it later on the USB's page. There is no default connection and no group setting: a USB with no ITMS website
  sends nothing to ITMS.
- Laptops go **straight from the Laptop Tool to the ITMS website**. The Hub keeps the address and key, hands them
  only to the USBs assigned to that connection, and is told how each sending ended. It never receives or forwards the
  laptop's specifications.
- A laptop that cannot be delivered **waits on the USB** and is retried against the same website. It is never sent
  to another website, also not when a Super Admin gives the USB a different one while it waits.

Only a **Super Admin** can add, change, test, enable, disable or remove a connection, activate a USB, or change a
USB's ITMS website, status or credential. The server decides this for every request; hiding the buttons is not the
guard. Other administrators can read the pages. They never see a key, and neither does a Super Admin after saving.

## Setting up the three ITMS websites

**ITMS API Connections → Add connection** (in the sidebar; until 2.15.0 it was under System Settings). One form:

| Field | What to enter |
|---|---|
| Name | What staff will recognise, e.g. `House Test`, `Own Server Production`, `Vercel Production` |
| Environment | Test, Staging or Production. Production is marked on every screen and asks for confirmation when enabled |
| ITMS website address | Only the website, e.g. `https://itms.yourcompany.com`. Production must be `https://` |
| API key | The key of **that** ITMS installation (its `ITMS_LAPTOP_TOOL_API_KEY`). Each installation has its own |
| This ITMS is on the same server or network as the Inspection Hub | Tick only for an ITMS website that runs on the Hub's own server or private network. Without it the Hub refuses to call internal addresses |

**Save and test** stores the connection and at once sends ITMS an empty request with the key. ITMS refuses the empty
request after it has accepted the key, so nothing is created there. The page then says one of: connected, incorrect
API key, website not reachable, not an ITMS website, and what to do.

A connection is **switched off when it is created**. Press **Enable** after a test that succeeded; only then is it
offered for USBs. Changing the address or the key tests again and leaves the connection switched off if that test
fails. **Disable** stops every USB assigned to it at its next sync. **Delete** (on every card of the list and on the
connection's page, since 2.15.1) erases the key, takes the connection out of the list and keeps the record of what was
sent to it. It is refused while a USB that is in use sends to the connection; retired USBs do not prevent it and are
released from it.

The environment of a connection cannot be changed once USBs use it or laptops were sent to it. Add a new connection
for the other environment instead.

### On this server

`itms.neksdev.tech` and `hoststg-itms.neksdev.tech` resolve to this same server, so their connections need the
"same server or network" box ticked for the Hub's test. The Vercel website does not.

## Activating a USB

**USB Management → USB devices → Activate a USB**: the USB's name, **ITMS submission access** (the enabled
connections, and from 2.12.1 **No permission (not approved for ITMS submission)**), and optionally a home
department. The Hub creates the USB id, assigns the chosen website or none, and shows the one-time code to enter
in the Laptop Tool.

A USB with no permission is a full inspection USB: it is activated, inspects, detects, reports and syncs. It gets
no ITMS website, the Hub refuses it the address and key of every connection, and the Laptop Tool has no Send to
ITMS button and says "ITMS submission is not enabled for this USB." The same list on the USB's page gives or takes
away the permission later (Super Admin only). Taking it away applies at the USB's next contact with the Hub:
laptops still waiting on the USB are kept and not sent, and no record is deleted.

The USB list shows each USB's ITMS website and environment. The USB's page shows it with whether the USB can send
right now, and for a Super Admin the one choice to change or remove it. Every change is in the USB's history and
the audit log (`USB_ITMS_DESTINATION`), with who and when.

## What the Laptop Tool does

1. At each sync it asks the Hub (`GET /v2/itms/permission`): which website, which environment, may I send. The
   answer never contains an address or key.
2. When it may, it fetches the address and key of **its own** connection (`GET /v2/itms/credential`). They are held
   in memory only and fetched again when the program starts. They are never written to the USB, a log or an export.
3. **Send to ITMS** posts the laptop to that website (`POST /api/devices/requests`, header `x-itms-api-key`,
   contract 1.0: unchanged).
4. Every laptop is one request with one id. The request is bound to the USB's website when it is made. When the
   website cannot be reached it waits on the USB (the file names the connection, never its address or key) and is
   retried with the same id, so ITMS never stores it twice.
5. When the USB's website is changed while a laptop waits, that laptop is held with the message "saved for … and
   this USB now sends to …". It goes out only if the USB is given its website back, or when a person presses Send
   to ITMS for that laptop again, which makes a new request for the new website.
6. It reports the outcome to the Hub (`POST /v2/itms/submissions`): request id, outcome, serial number, the
   connection and environment. **Submissions** in the Hub lists them: successful, pending, failed (see
   "Submissions and Retry" below).

The Laptop Tool has no setting for the destination. Screens show "ITMS website: House Test (TEST)".

A USB that is suspended, lost, revoked or held for an identity check is refused the key at once, and the Laptop Tool
drops the copy in memory at its next contact with the Hub (at the latest when the confirmation hours run out,
default 24).

## Where a laptop is after ITMS received it (2.12.2)

ITMS decides and records every step after receiving a laptop: initial QC, inventory, E-commerce, Final Testing,
Final QC, sale, shipment. The Hub does not copy that work and does not decide any of it. It asks:

- every 2 minutes, each **enabled** ITMS connection is sent `POST <address>/api/devices/requests/status` with up to
  200 request ids that this same connection confirmed, authenticated with this connection's own key;
- ITMS answers per request: received or not, a stage word, the QC channel (FC / SHP) and a time; from 2.15.0 also
  four optional fields: `final_testing_status`, `final_tested_at`, `shipment_status`, `shipped_at`;
- the Hub stores exactly that on the submission and shows it on the Overview (card **Workflow**) and under
  **Submissions** (columns **Stage in ITMS**, **Final Testing in ITMS**, **Shipment in ITMS**, **ITMS last
  answered**).

| ITMS answers | The Hub shows |
|---|---|
| `PENDING_INITIAL_QC` | Pending initial QC |
| `HARDWARE`, `SOFTWARE`, `QC` | Hardware, Software, QC (the ITMS inventory stage) |
| `ECOMMERCE` | E-commerce |
| `PENDING_FINAL_INSPECTION`, `PENDING_FINAL_QC` | Pending Final Inspection, Pending Final QC |
| `FINAL_CHECK_FAILED` | Final check failed |
| `APPROVED_FOR_DELIVERY` | Approved for delivery |
| `DELIVERED` | **Sold** (ITMS sends the word DELIVERED when a laptop is sold; whether it was shipped is reported apart, see below) |
| `REJECTED`, `REMOVED` | Rejected at initial QC, Removed in ITMS |
| nothing, an error, an unknown word | **Stage not available**, with the reason; the last reported stage is kept |

An ITMS website that does not have the status address yet (answers 404) is shown as "does not report stages yet":
its laptops stay "received", nothing more is claimed. A disabled connection is not asked. Laptops that are
Rejected or Removed are not asked about again. A **Sold** laptop can still be shipped, so it is asked about again,
less often (about once an hour), until ITMS reports its shipment as delivered; a sold laptop for which ITMS reports no
shipment at all (an older ITMS) is asked once a day. The key is never written to a log or a page.

### Final Testing and shipment (2.15.0)

Final Testing and shipment are recorded in ITMS only; the Laptop Tool sends those updates straight to ITMS. The Hub
reads four optional fields from the same stage answer and shows them as reported by ITMS:

| Field | Values ITMS can send | The Hub shows |
|---|---|---|
| `final_testing_status` | `none`, `pending_final_testing`, `pending_final_qc`, `approved`, `failed` | Not started, Pending Final Testing, Pending Final QC, Approved, Failed |
| `final_tested_at` | a time, or nothing | "tested" with the time |
| `shipment_status` | `not_shipped`, `shipped`, `delivered` | Not shipped, Shipped, Delivered |
| `shipped_at` | a time, or nothing | the time, beside the shipment |

A field ITMS does not send, or a word the Hub does not know, is shown as **Not reported by ITMS**. It is never
guessed and never a reason for the answer to fail, so an ITMS without these fields keeps working as before.

## Laptop Lifecycle: counts per stage from ITMS (2.15.0)

**Laptop Lifecycle** in the sidebar, and the card of the same name on the Overview, show how many laptops are in
each of the seven stages of the inspection workflow: Hardware Inspection, Software Testing, Initial QC, Inventory,
E-commerce, Final Testing, Final QC. There is no Sales, Sold, Shipping or Delivery stage.

- ITMS counts; the Hub only asks and stores the answer. Every 6 minutes, and when a Super Admin presses **Refresh
  now**, each **enabled** ITMS connection is sent `POST <address>/api/devices/lifecycle` with an empty request and
  this connection's own key. The answer has one line per stage: count, pending and blocked where ITMS has them,
  and ITMS's own definition of what it counts there.
- The Hub stores the last successful answer per connection (table `itms_lifecycle`) with the time ITMS gave it
  (**Last successful synchronization**). When a later try fails, the last answer stays on the page, marked as
  possibly out of date, with the reason. A number is never worked out or filled in by the Hub.
- An ITMS that does not have this address yet (answers 404) is shown as "This ITMS does not report lifecycle counts
  yet", with no numbers.
- Clicking a stage opens the laptops of that stage. That list is asked from ITMS at that moment
  (`{ stage, search, status, sort, page, page_size }`) and is not stored in the Hub. Search (Stock ID, serial
  number, name), the status filter (the status words ITMS itself reports for that stage), sorting and pages are
  applied by ITMS. The list has no price, customer or inspection content.
- Each connection is shown apart, with its name and environment. Counts of different ITMS websites are never added
  together.

The worker is the one that asks for stages; the setting `Itms:StatusWorker=false` stops both. There is no new
setting.

## Submissions and Retry (2.15.0)

**Submissions** in the sidebar lists every laptop a USB reported as sent: submission ID (the request id), serial
number, laptop ID when the inspection behind it has reached the Hub, USB, ITMS destination, status, when it was
first reported, the last attempt, the number of attempts and the error in words. Filters: **Successful** (received
by ITMS), **Pending** (saved on the USB, not sent yet), **Failed** (not received, API key refused, or rejected by
ITMS). Search takes part of a serial number, the start of a submission ID, or a USB id. A submission opens its own
page with everything recorded and its **history**: one line per report from the Laptop Tool and per check by the
Hub (table `itms_submission_events`; submissions from before 2.15.0 have one line, "Earlier state").

What **Retry** does, exactly. The Hub never holds a laptop's details (they go straight from the Laptop Tool to
ITMS), so it cannot send a laptop itself. Retry, Super Admin only:

1. is refused when ITMS already received the submission, when no ITMS destination was recorded for it, or when its
   destination connection was removed or is switched off. Nothing is asked in those cases;
2. otherwise asks the submission's **original** destination, with that connection's own key, whether it has this
   request id (`POST /api/devices/requests/status`, the request id only);
3. if ITMS has it: the submission is marked **Received (already there)**. It had arrived and only the confirmation
   was lost. Nothing is sent;
4. if ITMS does not have it: the retry is recorded on the submission (who, when, the answer). The laptop is still
   saved on its USB, and the Laptop Tool sends it again by itself to the same ITMS website with the same request
   id at the USB's next sync. ITMS treats a repeated request id as the same request, so a laptop cannot be stored
   twice;
5. if ITMS cannot be asked: that is said with the reason, and the retry is recorded;
6. for a submission ITMS **rejected**, the page says what really has to happen: the Laptop Tool does not send a
   rejected request again; correct what ITMS refused on the laptop and send it as a new request.

A retry never uses another ITMS website than the one recorded on the submission, also when the USB has been given
a different website since. Every retry is written to the submission's history and to the audit log
(`ITMS_SUBMISSION_RETRY`).

## Managing USBs (2.15.0)

- **One registration per USB.** A name belongs to one USB in use (compared without regard to capitals and spacing;
  an archived USB no longer holds its name). A second registration with the same name is refused: the page shows
  the existing registration with its current information and **Edit existing registration**, and nothing is created
  or changed. The database enforces it (unique index `ux_usb_devices_name`), also when two requests arrive together.
- **One registration per stick.** When a stick reports in under a second registration with the hardware serial
  number of a stick that already has one (`ux_usb_devices_fingerprint`), the second registration is put on hold and
  refused at every sync; the existing one is not touched. A Super Admin opens the held USB and either works on with
  the existing registration, or records that it is a different stick (two sticks can report one serial number),
  which ends the hold. Serial numbers that say nothing (shorter than 8 characters, or one repeated character) are
  not compared.
- **Edit registration** (USB page, or Edit in the list): name, home department, notes, ITMS submission access. The
  id, credential and history stay. Each change is in the USB's history and the audit log with the values before and
  after.
- **Many USBs at once.** Tick rows, or **Select all N USBs that match the filter**, then Enable, Disable, Revoke,
  Archive, Permission or ITMS destination. A confirmation page lists the USBs and asks for a reason before anything
  changes; the result page says for each USB whether it succeeded and, if not, why. Each USB is changed on its own,
  so a partial result is normal. Runs are kept in `usb_bulk_runs`.
  - Enable: suspended or lost becomes active. Disable: active becomes suspended. Revoke: the credential stops
    working at once, status and ITMS website stay, a new enrollment code is needed.
  - Archive: the USB is retired for good and hidden unless Show retired is ticked. **Nothing is ever deleted**:
    registration, history, inspections and submissions stay. There is no permanent delete.
  - Permission: gives or takes away the permission to send to ITMS (with the website to send to). ITMS
    destination: changes the website of USBs that already have permission; a USB without permission is reported as
    failed, not silently given permission. A switched-off website cannot be chosen.

## ITMS API Connections page (2.15.0)

Each connection shows: name, environment, API base URL, authentication method (API key in the `x-itms-api-key`
header), whether a key is stored (never the key), state, **Last successful synchronization** (the last time this
ITMS accepted this connection's key: a test, a laptop a USB reported as received, or a lifecycle answer), **Last
error**, Enable or Disable, **Test connection**, Edit and Delete. Several connections stand side by side, each with
its own key, stored encrypted as before.

## Laptop history from ITMS and references to ITMS (2.15.0)

The laptop history page of the Hub (Laptop Traceability, see `docs/platform/TRACEABILITY.md`) shows what ITMS
knows about a laptop beside the Hub's own records. Two more addresses of the ITMS website are used for that, with
the same connection and the same key as everything else:

| Address | Used for | When |
|---|---|---|
| `POST /api/devices/traceability` | Read the ITMS record of one laptop: Stock ID, stage, inspection reviews, Final Testing rounds with their answers, Final QC decisions, stage changes | A Super Admin presses **Refresh from ITMS** on a laptop's page, or the scheduled refresh when it is switched on |
| `POST /api/devices/traceability/references` | Leave a short reference on the ITMS laptop that points back to the Hub record | Only when a Super Admin confirms it on the confirmation page |

Rules:

- A laptop is asked only on a connection it was submitted through, or on a connection where a Super Admin linked
  it by its Stock ID. It is never asked on another website, and never by its model name.
- The answer is stored as received, with the time and the connection's environment. The same answer is not stored
  twice. Nothing of it changes the Hub's own records; where the two differ, both values are shown.
- An ITMS website without these addresses answers 404: the page says "This ITMS does not provide this yet" and
  everything else keeps working.
- A reference is sent once. It is refused when the connection's environment is not the one shown on the
  confirmation page, so a reference prepared for one environment cannot reach another.
- Every question, answer and reference is logged (time, who, connection, result, hash of the answer). The key and
  the address are never written to the log or shown.

**Scheduled refresh.** Off for every connection. On the connection's page a Super Admin can switch on "Refresh
laptop history from ITMS" with an interval from 30 minutes to 7 days. A round asks about at most 20 laptops,
only reads, and backs off after failures. It runs in the same worker as the stage checks (`Itms:StatusWorker`).

## Upgrade from 2.11 (migration 029)

- Every USB that was allowed to send gets, as its own, the connection it used until now (its own choice, else its
  group's, else the default). This is written to each USB's history as "migration 029".
- A USB that was not allowed to send has no ITMS website. A USB that was allowed but had no connection to use is
  no longer marked as allowed.
- The Hub relay is switched off and its setting removed from the screens. Connections that are not ITMS (employee
  performance, cloud, custom) are switched off; they have no screen in 2.12. Their rows and history stay.
- The migration keeps the previous values in three `migration_029_*` tables.
  `deploy/inspection-hub/rollback/029_usb_itms_destination.down.sql` restores them.

Laptop Tools older than 2.12 keep working with a 2.12 Hub: they are told the same website. They bind a waiting
laptop to its website at the first attempt instead of at creation.

## What is still true about the shared key

Each ITMS website has one key for all its USBs. A USB that was allowed to send has held that key in memory. Taking
the website away from a USB stops the program; it cannot make ITMS refuse a copy of the key somebody extracted.
When a USB may have been misused: remove its website **and** replace the key in that ITMS and in its API
connection. The other USBs of the connection get the new key at their next sync.

## Not in 2.12 (still true in 2.15)

- The Hub relay (Hub forwards inspections to ITMS) and employee performance reporting have no screen and are
  switched off. Their server code and tables are still present and are not used.
- The admin-key API (`/v2/admin/usb*`) can still register a USB and change its status. It cannot assign an ITMS
  website, so a USB made that way sends nothing to ITMS until a Super Admin assigns one. From 2.15.0 it answers 409
  `USB_ALREADY_REGISTERED` with `existing_registration_id` when the name belongs to a USB in use.
