# Sending to ITMS (2.4.0, destination per USB since 2.12.0)

> 2.12.0: the Hub side is now **API Connections** and one ITMS website per USB. See
> [API-CONNECTIONS.md](API-CONNECTIONS.md). This page describes the sending itself, which is unchanged.

DETECT sends a laptop's specifications **directly** to ITMS. The Inspection Hub does not carry the data: it decides
whether a USB may send, and it keeps the ITMS address and key. Staff never see, type or store a key.

## How one sending works

1. In DETECT press **Send to ITMS**. No inspection or QC result is needed first.
2. The program asks the Hub: is this USB active, and which ITMS website was it given?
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
| Activated, no ITMS website assigned | "No ITMS website is assigned to this USB …" | Nothing is sent |
| The USB's website was changed while a laptop waits | "saved for … and this USB now sends to …" | It stays on the USB; it is never moved to the other website |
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

**System Settings → API Connections**: every ITMS website with its name, environment, address and state. The key is
stored encrypted and shown only as "ends in ••••1234". **USBs**: each USB has one ITMS website, chosen at activation.
Only a Super Admin changes either. Details: [API-CONNECTIONS.md](API-CONNECTIONS.md).

**Hours without confirmation** (default 24): how long a USB may keep sending without the Hub confirming again. It
has no screen since 2.12.0; the stored value keeps applying.

## Routes (USB key required)

| Route | Purpose |
|---|---|
| `GET /v2/itms/permission` | `{ allowed, reason, message, permission, status, sha256, valid_hours, checked_at, profile, profile_name, environment }`; never an address or key |
| `GET /v2/itms/credential` | Address, environment and key of the one connection assigned to an active, unheld USB; `Cache-Control: no-store`; each delivery is a USB event |
| `POST /v2/itms/submissions` | The outcome of one sending: `request_id, outcome, error_category, http_status, serial_number, profile, environment` |
| `POST /v2/usb/heartbeat` | Reply gains `itms` (the permission object) and `qc_approvers`. Older desktop versions ignore both |

## Security: what this does and does not guarantee

- The key is encrypted in the Hub's database (ASP.NET Data Protection) and travels only over HTTPS. The desktop
  refuses an ITMS address that is not HTTPS.
- Logs hold the address, the status code and the request id. They never hold the key, a header or the answer's text.
- Removing a USB's ITMS website (or suspending the USB) stops the **program** at its next contact with the Hub, and at the latest when the
  allowed hours run out.
- **Limit that cannot be removed in this version:** each ITMS website has one shared key. A USB that was permitted has held that
  key in memory. Withdrawing the permission cannot make ITMS refuse a copy of the key that someone extracted. When a
  USB may be lost or misused: remove its website **and** replace the key in ITMS and in its API connection. Every
  USB of that connection receives the new key at its next sync.
- Stronger options for a later version, both needing changes in ITMS: one key per USB in ITMS, or short-lived
  tokens issued by the Hub and checked by ITMS. A Hub gateway (the Hub forwards the data) would also allow true
  per-USB revocation, but it was decided that sending stays direct.

## Compatibility

- ITMS: nothing changed. Same route, header and contract 1.0.
- Hub 2.4.0 with desktop 2.3.1 or older: works as before. Those versions never ask for the key.
- Desktop 2.4.0 with Hub 2.3.1: everything works except Send to ITMS, which says the Hub must be updated.
- ITMS settings saved on a USB by a 1.x version are kept and never used.
- The old relay (Hub forwards inspections to ITMS) is switched off and has no screen since 2.12.0.
