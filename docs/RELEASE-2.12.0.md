# Release 2.12.0: API Connections, one ITMS website per USB

How it works and how to set it up: [API-CONNECTIONS.md](API-CONNECTIONS.md).

State on 2026-12-21: published on GitHub, and **the Inspection Hub in production runs 2.12.0** (migrations `028` and
`029` applied; record in [platform/INSPECTION_HUB_DEPLOYMENT.md](platform/INSPECTION_HUB_DEPLOYMENT.md)). The Windows program is an unsigned preview ([CODE-SIGNING.md](CODE-SIGNING.md)). Nothing in this release was run on a
real laptop or against a real ITMS key: see "What was tested" below.

## What changed

**Hub**

* **System Settings → API Connections** is the one place for ITMS websites. One form: name, environment, website
  address, API key. **Save and test** checks the key against the website at once. A connection is enabled
  separately, and only after a test that succeeded.
* **Each USB sends to exactly one ITMS website.** Activation asks "Which ITMS website should this USB connect to?"
  and lists only enabled connections. There is no default connection and no group setting any more.
* **Only a Super Admin** can change connections, activate a USB, or change a USB's ITMS website, status, credential
  or enrollment code. The server refuses everyone else, whatever the page showed, and records the attempt.
* A production address must be `https://`. A connection's environment cannot be changed while it is in use.
* **ITMS submissions** lists what each USB sent, to which website and environment, and how it ended.
* Replacing a key or address switches the connection off until the new one has passed a test.
* Removed screens: API & Environments, the guided connection set-up, default and backup connections, delivery
  queues, the ITMS profile of a USB group, the relay settings, "permission to send" with a reason.

**Laptop Tool**

* A waiting laptop is bound to the USB's ITMS website when it is saved. It is never sent to another website, also
  when it was never tried. Before, an untried laptop followed the USB to its new website.
* Screens name the destination ("ITMS website: House Test (TEST)"). Nothing about it can be set on the laptop.
* Sending, retry, request ids, the QR Code and the ITMS contract are unchanged.

## Upgrading

* Migration `029` runs when the Hub starts. Each USB that was allowed to send gets the connection it used until
  now as its own; this is written to its history. USBs that were not allowed to send stay without one.
* The relay is switched off. Connections that are not ITMS are switched off and have no screen.
* Laptop Tools from 1.8.0 on keep working with the 2.12 Hub. A 2.12 Laptop Tool works with a 2.10 or 2.11 Hub.
* Rollback: start the previous Hub release; it runs on the migrated database. To also restore the previous USB
  settings, run `deploy/inspection-hub/rollback/029_usb_itms_destination.down.sql`.

## To do by hand after the upgrade

1. Sign in as Super Admin, open **System Settings → API Connections**.
2. For each ITMS website add a connection (or edit the existing "ITMS laptop intake"): name, environment, address,
   and that website's own API key (`ITMS_LAPTOP_TOOL_API_KEY` of that installation). For an ITMS website on the
   Hub's own server, tick "This ITMS is on the same server or network as the Inspection Hub".
3. Check that the page says the key was accepted, then press **Enable**.
4. Open each USB that should send (**USB Management → USB devices**) and choose its ITMS website. New USBs get
   theirs at activation.
5. Put the 2.12.0 Laptop Tool on the USBs. Older versions still send, but may move a not-yet-tried waiting laptop
   to a USB's new website.

## What was tested

| Check | Result |
|---|---|
| Hub tests (`server/BBTech.Api.Tests`, PostgreSQL 18) | 323 passed, 0 failed. Before the change: 313 passed |
| Laptop Tool tests on Windows CI, tagged commit | 1,382 passed, 0 failed; Release build; every screen drawn; the program started |
| Three ITMS websites with three keys (in-process stand-in): add, test, enable | Passed (`ApiConnections212Tests`) |
| Wrong key, unreachable address, plain-HTTP production, address with a path or user name | Refused or reported as expected |
| Each USB receives only its own connection's address and key; a USB without one receives nothing | Passed |
| Admin who is not Super Admin: 13 hand-made change requests | All 403, nothing changed, each audited |
| Direct sending end to end with the real Laptop Tool client code: offline, retry, no duplicate, destination changed while waiting, USB suspended | Passed |
| Migration 029 and its rollback script, on generated data and on a copy of the production database | Only the expected rows changed; rollback restored them (per-table checksums) |
| Previous Hub release (2.10.0) started on the migrated copy | Main pages answer |
| New pages in a real browser (Chromium, desktop and phone width) on the migrated copy | Add, wrong key, correct key, enable, activate, change a USB's website; no horizontal overflow, no script errors |
| The real House/Test ITMS website with a made-up key | The Hub reported "Incorrect API key"; nothing was created there |

Not tested: a successful connection to any real ITMS website (no real key was used); the Vercel website; the
Windows program on a real laptop.

## Left in place, unused

The Hub relay and employee performance reporting have no screen and are switched off. Their code, tables and tests
are still in the repository. The admin-key API can still register a USB and change its status; it cannot assign an
ITMS website.
