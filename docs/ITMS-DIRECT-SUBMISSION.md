# Sending to ITMS and API management (2.4.0)

DETECT sends a laptop's specifications **directly** to ITMS. The Inspection Hub does not carry the data: it decides
whether a USB may send, and it keeps the ITMS address and key. Staff never see, type or store a key.

## How one sending works

1. In DETECT press **Send to ITMS**. No inspection or QC result is needed first.
2. The program asks the Hub: is this USB active, and does it hold the separate permission to send?
3. When yes, the Hub hands over the ITMS address and key. They stay **in memory only**; they are never written to
   the USB, a log, an export or a screen. They are fetched again each time the program starts.
4. The program sends the laptop to ITMS (`POST /api/devices/requests`, contract 1.0, header `x-itms-api-key`,
   unchanged since 1.1.0) and shows what ITMS answered.
5. **Received** is shown only when ITMS itself confirmed it. Anything else is shown as waiting or rejected.
6. The program tells the Hub the outcome only (received, rejected, failed, unauthorised). The Hub never receives
   the specifications.

## What staff see

| Situation | Screen | What happens |
|---|---|---|
| USB not activated | "Not possible: this USB has not been activated" | Nothing is sent |
| Activated, no permission | "Not allowed … Ask your administrator" | Nothing is sent |
| Permission, ITMS answers | "Received by ITMS (Request #n)" | Proof kept on the USB for 90 days |
| No internet, or ITMS down | "Waiting to be sent … ITMS has NOT confirmed it" | Saved on the USB, retried after each sync (1, 2, 4 … 30 minutes) |
| ITMS refuses the details | "Rejected by ITMS" with the reason | Not retried; detect again and send as a new request |
| ITMS refuses the key | "ITMS did not accept this USB's authorization" | Waits; the next contact with the Hub fetches the current key |
| Same laptop sent again | "Received by ITMS" already shown | **Send again as a new request** asks for confirmation first |
| Permission older than allowed | "Connect to the internet so the Inspection Hub can confirm it" | Nothing is sent until the Hub answers |
| Computer clock moved back | same | Nothing is sent until the Hub answers |

One laptop is one request. A waiting request is sent again with exactly the same text and request id, and the QR
Code uses the same id, so retrying or scanning cannot add the laptop to ITMS twice.

## In the Hub

**API management** (Configuration): the list of integrations with name, service, environment (test, staging,
production), address, state, connection test, last success and last error. The credential is stored encrypted and
shown only as "ends in ••••1234". Only a Super Admin can change anything; every change is in the audit log with who
and when. *Test connection* sends an empty request that ITMS refuses, so nothing is created there.

**Permission to send** is on each USB's page: **Allow direct ITMS submission**, off by default, separate from
activation. Granting and withdrawing need a reason and record who and when.

**Hours without confirmation** (default 24, 1 to 720): how long a USB may keep sending without the Hub confirming
the permission again.

## Routes (USB key required)

| Route | Purpose |
|---|---|
| `GET /v2/itms/permission` | `{ allowed, reason, message, sha256, valid_hours, checked_at }`; never a key |
| `GET /v2/itms/credential` | Address, environment and key for an active, unheld, permitted USB; `Cache-Control: no-store`; each delivery is a USB event |
| `POST /v2/itms/submissions` | The outcome of one sending: `request_id, outcome, error_category, http_status, serial_number` |
| `POST /v2/usb/heartbeat` | Reply gains `itms` (the permission object) and `qc_approvers`. Older desktop versions ignore both |

## Security: what this does and does not guarantee

- The key is encrypted in the Hub's database (ASP.NET Data Protection) and travels only over HTTPS. The desktop
  refuses an ITMS address that is not HTTPS.
- Logs hold the address, the status code and the request id. They never hold the key, a header or the answer's text.
- Withdrawing a USB's permission stops the **program** at its next contact with the Hub, and at the latest when the
  allowed hours run out.
- **Limit that cannot be removed in this version:** ITMS has one shared key. A USB that was permitted has held that
  key in memory. Withdrawing the permission cannot make ITMS refuse a copy of the key that someone extracted. When a
  USB may be lost or misused: withdraw the permission **and** replace the key in ITMS and in API management. Every
  permitted USB receives the new key at its next sync.
- Stronger options for a later version, both needing changes in ITMS: one key per USB in ITMS, or short-lived
  tokens issued by the Hub and checked by ITMS. A Hub gateway (the Hub forwards the data) would also allow true
  per-USB revocation, but it was decided that sending stays direct.

## Compatibility

- ITMS: nothing changed. Same route, header and contract 1.0.
- Hub 2.4.0 with desktop 2.3.1 or older: works as before. Those versions never ask for the key.
- Desktop 2.4.0 with Hub 2.3.1: everything works except Send to ITMS, which says the Hub must be updated.
- ITMS settings saved on a USB by a 1.x version are kept and never used.
- The old relay (Hub forwards inspections to ITMS) is untouched and stays switched off.
