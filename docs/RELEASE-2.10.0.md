# Release 2.10.0: ITMS readiness, permanent USB identity, speed

Also see: [PERFORMANCE-2.10.0.md](PERFORMANCE-2.10.0.md) (measurements), [ISSUE-REGISTER.md](ISSUE-REGISTER.md) (every
known issue and its state), [INTEGRATIONS.md](INTEGRATIONS.md) section 1a (ITMS statuses).

## ITMS permission and sending

The reported problem: a USB authorised for ITMS was told "Sending to ITMS is switched off in the Inspection Hub". The
real cause was that the ITMS connection in the Hub had no address and no key, but the Hub checked the on/off switch
before the configuration, so the message named the wrong cause.

* The Hub now keeps two things apart: **ITMS permission** (Not authorised, Authorised, Suspended) and **Sending now**
  (Ready to send, Connection not configured, Connection test required, Connection inactive, Sending disabled,
  Suspended). It reports the first real problem, says who can fix it and links to the exact place.
* The USB page and the USB list show the effective state, the same one the laptop gets, instead of the stored flag.
* Granting permission says at once whether the USB can send now, or what is still missing.
* The older API & Environments form can no longer switch on a connection that never passed a test.
* The Laptop Tool shows the permission and the sending state on separate lines, the exact reason, the USB's id and
  name, and a **Refresh permission** button.
* Why 1.x worked: it kept the ITMS key on every USB. Since 2.4.0 the key is kept only in the Hub, so it has to be
  entered once in Connections. The USB page now says this where the problem shows.

Nothing bypasses the permission. Duplicate protection (`request_id`) and the one-path rule are unchanged.

## Permanent USB identity

* Every USB keeps its id (`BBT-USB-0001` ...) for good: a database trigger refuses any change to it (migration `027`).
  No id is generated or changed by the migration.
* Rename a USB on its page (audited). The new name reaches the USB with its next sync.
* USB list: search by id, name, group, app version or connection; filter by status and by ITMS state; copy the id.
* **Printable labels** with a QR code, one USB or several on one sheet. The QR code holds only the USB's page address
  in the Hub (or just the id): never a key or an activation code. USBs stay shared; none is assigned to a person.
* The Laptop Tool shows the USB's id and name in the top bar, on the start screen and in USB & Sync.
* An enrolled USB SSD that Windows reports as a fixed disk is now found (a removable stick still comes first; the
  Windows drive and network drives never).

## Speed

* Laptop status and ITMS delivery show 100 rows per page instead of up to 500 at once: 246 KB to 64 KB and 359 KB to
  83 KB; the browser's long tasks on these pages went from 81 and 59 to 0.
* A Hub link is fetched when the pointer rests on it (speculation rules), so most clicks find the page ready:
  measured 35 to 137 ms per click at a 70 ms round trip. Sign-in, sign-out, theme and downloads are never prefetched.
* The cross-fade between pages is gone.
* At most 40 database connections (the database server is shared; 2.9.0 could take all 100 under heavy load).
* The Laptop Tool no longer sends the older `/v1` calls, which the Hub refused every time, including the whole older
  queue after every saved test (issue register KB-12).

## Database

Migration `027_usb_id_permanent` adds one trigger and one function. It changes no rows. 2.9.0 runs on the migrated
database (it never changes a USB id). Undo: `DROP TRIGGER usb_devices_id_permanent ON usb_devices; DROP FUNCTION
bbtech_usb_id_permanent();`

## Not switched on

No integration was enabled by this release, and production sending was not activated. To send to ITMS, a Super Admin
enters the ITMS address and key in **System Settings, Connections**, runs **Test**, then **Activate**, and authorises
each USB on its page.

## Windows program

The Laptop Tool 2.10.0 is **not code-signed**: no certificate is available yet (issue register SD-01, MI-08). Windows
will show "Unknown publisher" and SmartScreen may warn; Smart App Control blocks it. It is attached to the GitHub
release as an unsigned preview and is **not** published to the stable update channel, which takes only signed programs.
The signing pipeline is ready and runs as soon as the certificate is set up (docs/CODE-SIGNING.md).

## Tests

* Hub: 312 tests, all passing (13 new: ITMS readiness and its order, list/page/laptop agreement, grant message,
  filters, old-page activation rule, permanent id, rename, labels without secrets, paging, prefetch rules, connection
  limit).
* Laptop Tool core: 1,300 tests (new: ITMS statuses, USB drive choice, the USB name from the Hub, the `/v1` rule and a
  source check that fails the build if a `/v1` call is added without it). Windows CI runs all of them; 10 need Windows
  and are run there only.
* Not tested on real hardware yet: the USB badge on a real screen, a USB SSD enclosure, a printed label scanned by a
  phone, and a real ITMS submission (needs the ITMS address and key).
