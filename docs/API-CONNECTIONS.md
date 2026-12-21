# API Connections: ITMS websites and USBs (2.12.0)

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

**System Settings → API Connections → Add connection.** One form:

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
fails. **Disable** stops every USB assigned to it at its next sync. **Remove** needs the connection to have no USBs;
it erases the key and keeps the history.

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
   connection and environment. **ITMS submissions** in the Hub lists them: received, waiting, rejected.

The Laptop Tool has no setting for the destination. Screens show "ITMS website: House Test (TEST)".

A USB that is suspended, lost, revoked or held for an identity check is refused the key at once, and the Laptop Tool
drops the copy in memory at its next contact with the Hub (at the latest when the confirmation hours run out,
default 24).

## Where a laptop is after ITMS received it (2.12.2)

ITMS decides and records every step after receiving a laptop: initial QC, inventory, E-commerce, Final Inspection,
Final QC, delivery. The Hub does not copy that work and does not decide any of it. It asks:

- every 2 minutes, each **enabled** ITMS connection is sent `POST <address>/api/devices/requests/status` with up to
  200 request ids that this same connection confirmed, authenticated with this connection's own key;
- ITMS answers per request: received or not, a stage word, the QC channel (FC / SHP) and a time;
- the Hub stores exactly that on the submission and shows it on the Dashboard (card **Workflow**) and under
  **ITMS submissions** (column **Stage in ITMS**).

| ITMS answers | The Hub shows |
|---|---|
| `PENDING_INITIAL_QC` | Pending initial QC |
| `HARDWARE`, `SOFTWARE`, `QC` | Hardware, Software, QC (the ITMS inventory stage) |
| `ECOMMERCE` | E-commerce |
| `PENDING_FINAL_INSPECTION`, `PENDING_FINAL_QC` | Pending Final Inspection, Pending Final QC |
| `FINAL_CHECK_FAILED` | Final check failed |
| `APPROVED_FOR_DELIVERY`, `DELIVERED` | Approved for delivery, Delivered |
| `REJECTED`, `REMOVED` | Rejected at initial QC, Removed in ITMS |
| nothing, an error, an unknown word | **Stage not available**, with the reason; the last reported stage is kept |

An ITMS website that does not have the status address yet (answers 404) is shown as "does not report stages yet":
its laptops stay "received", nothing more is claimed. A disabled connection is not asked. Laptops that are
Delivered, Rejected or Removed are not asked about again. The key is never written to a log or a page.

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

## Not in 2.12

- The Hub relay (Hub forwards inspections to ITMS) and employee performance reporting have no screen and are
  switched off. Their server code and tables are still present and are not used.
- The admin-key API (`/v2/admin/usb*`) can still register a USB and change its status. It cannot assign an ITMS
  website, so a USB made that way sends nothing to ITMS until a Super Admin assigns one.
