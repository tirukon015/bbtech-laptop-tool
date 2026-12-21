# Integrations: ITMS submission and employee performance reporting (2.9.0, ITMS readiness 2.10.0)

> **2.12.0: read [API-CONNECTIONS.md](API-CONNECTIONS.md) first.** The connection screens, the guided set-up, the
> default connection, backup connections, the group profile and the delivery-queue pages described below were
> removed. ITMS connections are managed on one page and each USB has exactly one. The Hub relay and employee
> performance reporting are switched off and have no screen; their server code, tables and the formats described here
> are unchanged and unused. The address guard (section 3) and the data model (section 7) still apply.

Every system the Inspection Hub sends data to is a **connection**, managed in one place:
**System Settings, Connections** (`/dashboard/connect`). This document describes how connections, routing, the two
delivery queues and the employee performance format work, and what is still needed from the other systems' owners.

## 1. The two integrations, kept apart

| | ITMS: laptop inspection submission | Employee performance: reporting |
|---|---|---|
| What is sent | One laptop inspection (hardware identity and results) | Per-employee figures for a closed period |
| Who sends it | The laptop itself (DIRECT path, default) or the Hub relay (RELAY path) | Always the Hub |
| Format | ITMS contract 1.0 (`docs/ITMS-LAPTOP-TOOL-CONTRACT.md`), owned by ITMS | `bbtech.employee-performance/1` (section 6), configurable endpoint |
| Duplicate protection | `request_id` per inspection revision; ITMS answers `already_received` | `Idempotency-Key` per connection, period and revision |
| Queue | ITMS delivery queue (`itms_outbox`) | Performance delivery queue (`performance_deliveries`) |
| Connection type | `ITMS` | `PERFORMANCE` |

They share the connection store, the address guard, the attempt log and the audit history, and nothing else: separate
keys, addresses, endpoints, switches, queues, retries and tests. Switching one off never affects the other.

The direct ITMS submission from the laptop (2.5.0) is unchanged: the Hub hands each USB the key of its own connection
and the laptop reports the outcome back. Only one of the two ITMS paths is active at a time (API & Environments,
"How laptops are sent"); the relay never sends a laptop that ITMS already received by direct sending (section 5).

## 1a. Can this USB send to ITMS? (2.10.0)

Two separate questions, shown separately on the USB's page, in the USB list and in the Laptop Tool:

* **ITMS permission**: has a Super Admin authorised this USB? *Not authorised*, *Authorised* or *Suspended*.
* **Sending now**: can it actually send at this moment? The Hub checks in this order and reports the first problem:

| Status | Meaning | Who fixes it, and where |
|---|---|---|
| Suspended | The USB itself is not active (suspended, lost, retired) or is on hold | Super Admin, the USB's page |
| Not authorised | Never granted, or withdrawn | Super Admin, the USB's page, ITMS section |
| Sending disabled | The Hub sends for the laptops (relay path), so laptops do not send themselves | Super Admin, API & Environments, "How laptops are sent" |
| Connection not configured | No connection chosen, or its address or key is missing | Super Admin, Connections: enter the ITMS address and key |
| Connection test required | Address and key saved, switched off, never tested successfully | Super Admin, Connections: Test |
| Connection inactive | Tested successfully, then switched off | Super Admin, Connections: Activate |
| Ready to send | All of the above are fine | Nothing to do |

The Laptop Tool shows both lines, the exact reason, and a **Refresh permission** button, which asks the Hub again
straight away instead of waiting for the next sync. Granting permission on the USB's page says at once whether the
USB can send now, or what is still missing.

**Why 1.x sent without any of this.** Versions 1.x kept the ITMS address and key in each USB's settings, where any
laptop the USB was plugged into could read the key. Since 2.4.0 the key is kept only in the Inspection Hub and handed
to an authorised USB when it sends; the copy on old USBs is not used. So after updating from 1.x, the ITMS address and
key have to be entered once in Connections. Getting a new key from ITMS for this is better than reusing the old one,
because the old one may still be on USBs that never ran 2.x (issue register SD-09).

Nothing here bypasses the permission, the duplicate protection (`request_id`) or the rule that only one path sends.

## 2. Connections

Each connection has: a permanent **connection ID** (UUID), a name, a service type, an environment (production, staging,
test; cloud or custom for the other types), a server address, an endpoint (performance), the sign-in method (API key in
a header, bearer token, user name and password, or none for cloud and custom services), the key, a status, an on/off
switch, the last test and its result, the last successful test, the last error, and who created and changed it when.

Any number of connections per type can exist: for example ITMS production, ITMS production backup, ITMS staging.

* **Keys** are encrypted on the server (ASP.NET Data Protection) and never shown again: pages show only
  "ends in ••••abcd". They never appear in logs, pages, answers or the audit history. Replacing a key is audited.
* **Only a Super Admin** can add, change, test, activate, deactivate or archive a connection, change routing or
  reporting, and retry or cancel deliveries. This is enforced on the server for every `/dashboard/connect/` and
  `/dashboard/api/` form, not only by hiding buttons. Other administrators can look.
* **Archive** instead of delete: an archived connection is no longer used, its key is erased, and its history stays
  (submissions, attempts, reports, audit). A connection that still has queued work cannot be archived.
  A connection used as a backup is unlinked when archived (recorded).

### The guided set-up (six steps)

1. **Choose the type**: ITMS, Employee performance, Cloud service, Custom integration.
2. **Name and server address** (and environment; for performance also the endpoint). Nothing is sent yet.
3. **Sign-in details**: method and key.
4. **Test the real connection**: ITMS is asked with an empty request, which it refuses with a validation error when the
   key is accepted (nothing is created there); other services are read with GET on the test page (or the endpoint).
5. **Save**: the connection stops being a draft. Saving without a successful test is allowed, but such a connection
   cannot be activated.
6. **Activate** separately. A successful test never switches anything on. Production activation asks for confirmation.

Changing the address, endpoint, test page or key makes the connection "not tested" again.

## 3. The address guard (SSRF protection)

The Hub only connects where a Super Admin pointed it, and only to the internet:

* Addresses must start with `https://`.
* Names and literal addresses on this server or a private network are refused when saved: `localhost`, `.local`,
  `.internal`, loopback, private ranges (10/8, 172.16/12, 192.168/16), carrier-grade NAT and Tailscale (100.64/10),
  link-local and cloud metadata (169.254/16), documentation, benchmark, multicast and reserved ranges, IPv6 loopback,
  unique-local, link-local, site-local, IPv4-mapped and NAT64 forms.
* Every connection is checked again **when it is made**: the name is resolved and the request is refused before a byte
  is sent if any resolved address is internal (this also defeats DNS rebinding).
* Redirects are never followed, cookies and proxies are not used, and answers are read up to 64 KB.
* A legitimate internal service can be allowed for one connection only, by a Super Admin, with a written reason
  (Advanced on the connection's page). The authorisation is audited and withdrawing it switches the connection off.

## 4. Routing

**Which ITMS connection a laptop goes to**, for both paths, is decided per USB:

1. the USB's own connection (chosen on the USB's page), else
2. its USB group's connection, else
3. the default ITMS connection.

Production is never swapped for staging: environments are part of the connection, and a backup must be in the same
environment as its main connection. Nothing is ever sent to all connections at once.

**Backup** (optional, ITMS relay and performance only): a connection can name another connection of the same type and
environment as its backup, and after how many failed attempts to use it (1 to 5). The backup is used for an item only
when **every** attempt to the main connection certainly never arrived (the name did not resolve, the connection was
refused, the secure connection failed). After a timeout, or any answer from the main connection, the item stays with
the main connection, because the main system may already have it. An item is bound to the connection of its first
attempt and keeps it; when it moves to the backup it is bound to the backup for good, and records `used_backup`.

## 5. Delivery queues

Both queues run in the background (the ITMS relay on its configured interval when switched on, performance reporting every 30 seconds). Page
requests never wait for another system, and an outage of ITMS or the performance system never makes the Hub
unavailable: items wait and are retried.

| Shown as | ITMS queue states | Performance queue states |
|---|---|---|
| Pending | PENDING, HELD | PENDING |
| Processing | PROCESSING | PROCESSING |
| Retry scheduled | FAILED, UNCONFIRMED | RETRY_SCHEDULED |
| Failed | GAVE_UP | FAILED |
| Successful | SYSTEM_ACCEPTED, REVIEWER_APPROVED, REVIEWER_REJECTED | SUCCEEDED |
| Cancelled | CANCELLED | CANCELLED |

* **Idempotency**: an ITMS item keeps its `request_id` for ever, and a performance report keeps its idempotency key, so
  a retry can never create a second record. Claiming an item uses a lease (`PROCESSING` with `lease_until`), so two
  Hub processes never send the same item at once, and an item left by a crash is picked up when its lease ends.
* **Bounded retries** with increasing waits (1 minute up to 6 hours): ITMS at most `itms.relay.max_attempts` (12),
  performance `performance.max_attempts` (10). Then the item is Failed and stays visible.
* **Refusals are not retried**: ITMS 400/404/413/422 and performance 400/404/405/410/413/415/422, or an answer that says
  `success:false` or `accepted:false`. A refused key (401/403) is retried, because a key can be corrected.
* **Retry and cancel** (Super Admin, audited) on the queue pages. Retry sends the same request to the same connection.
  Cancel needs a reason and keeps the item and its history. A cancelled ITMS item is not sent again, not even by
  "Send to ITMS".
* **Every attempt** is recorded in `integration_attempts`: queue, item, connection, environment, backup or not, time,
  duration, HTTP status, result and a short reason. A connection's "View activity" shows its attempts, its items and
  its change history.
* **Reconciliation with direct sending**: before the relay's first attempt for a laptop, it checks whether ITMS already
  received the same serial number through direct sending on the same connection; if so the relay item is Cancelled with
  that reason instead of being sent. Existing queue rows were not re-labelled by the upgrade: the four production rows
  that were PENDING stay PENDING.
* A connection that is switched off, not saved, archived or without a key makes its items wait (re-checked every
  5 minutes) without counting an attempt.

## 6. Employee performance reporting format

The payload is built from exactly the figures on the Hub's Performance page (`EmployeePerformance.RankingAsync`). No
score, ranking or productivity formula is invented. It is a snapshot: the stored `payload_json` is what is sent, on
every attempt.

`POST {server address}{endpoint}` with headers `Content-Type: application/json`, `Idempotency-Key`,
`X-BBTech-Delivery-Id`, `X-BBTech-Schema: bbtech.employee-performance/1`, and the connection's sign-in.

```json
{
  "schema": "bbtech.employee-performance/1",
  "source": "BBTech Inspection Hub",
  "delivery_id": "8d4b…",
  "revision": 1,
  "period": { "kind": "WEEKLY", "start": "2026-12-07", "end": "2026-12-13", "time_zone": "Asia/Kuala_Lumpur" },
  "generated_at": "2026-12-15T01:00:00.000Z",
  "rules": { "inspections": "…", "employee": "…", "pass_rate": "…" },
  "employees": [
    {
      "record_id": "sha256 of employee, period kind and start",
      "employee_id": "EMP-0012",
      "employee_ref": "permanent Hub user id",
      "total_inspections": 41, "passed": 35, "failed": 4, "incomplete": 2,
      "pass_rate": 89.7, "unique_laptops": 39, "active_days": 5,
      "previous_period": { "total_inspections": 38, "passed": 33, "failed": 3, "incomplete": 2, "pass_rate": 91.7 }
    }
  ],
  "unattributed_inspections": 0
}
```

* `period.end` is inclusive. Weeks run Monday to Sunday. Days and months follow the Hub's reporting time zone.
* `employee_id` is the employee number; `employee_ref` is the Hub's permanent user id, stable across renames.
* **Names and departments are not sent** unless "Include employee names" / "Include departments" is switched on for
  that connection (`name`, `departments`). Switch them on only when the receiving system is authorised to hold them.
* `pass_rate` is passed / (passed + failed) in percent with one decimal; null when there were none. Incomplete
  inspections are not failures.
* Inspections that name no known employee are counted in `unattributed_inspections`, never assigned to anyone.
* **Answers**: any 2xx is success unless the body says `"success": false` or `"accepted": false`; `409` means
  "already received" and counts as delivered.

**Schedule** (per connection): Off, Daily, Weekly or Monthly, plus a wait after the period ends (default 24 hours, so
laptops that were offline have synced). Reporting starts with the current period when switched on; earlier periods are
sent only on request ("Send this period"). Each period is sent once; sending a reported period again is an explicit
**correction**: the next revision, with its own idempotency key and `revision` in the body.

If the receiving system needs a different format, endpoint or fields, the builder (`PerformanceReporting.BuildAsync`)
is the one place to change, under a new schema name.

## 7. Data model (migration 026)

* `integrations`: new `connection_id`, `endpoint_path`, `allow_internal` and reason, `backup_code`, `failover_after`,
  `report_period`, `report_delay_hours`, `report_names`, `report_departments`, `report_from`, `created_at`,
  `created_by`, `saved_at`; type `PERFORMANCE`. Keys stay in `secret` (encrypted) with `secret_hint`.
* `itms_outbox`: new states `PROCESSING`, `GAVE_UP`, `CANCELLED`; `connection_code`, `environment`, `used_backup`,
  `lease_until`, `cancelled_at`, `cancelled_by`, `cancel_reason`.
* `integration_attempts`: every delivery attempt of both queues.
* `performance_deliveries`: the performance queue (one row per connection, period and revision).
* USB and group routing: `usb_devices.integration_code`, `usb_groups.integration_code` (from 2.5.0 and 2.7.0).
* History: `audit_logs` (append-only): `API_CONNECTION_*`, `API_ROUTING_CHANGED`, `API_INTERNAL_ADDRESS`,
  `API_REPORTING_CHANGED`, `PERFORMANCE_REPORT_QUEUED`, `DELIVERY_RETRY`, `DELIVERY_CANCELLED`.

Additive: 2.8.0 runs on the migrated database. The tested undo is
`deploy/inspection-hub/rollback/026_integration_platform.down.sql`.

## 8. What is still needed from outside

Nothing is switched on in production. To go live, the owners of the other systems need to provide:

**ITMS**
1. The ITMS API address for production (and for staging, if laptops should be tested against it).
2. An API key for each environment, issued for the Inspection Hub / laptops.
3. Confirmation that the relay may be used (the Hub sending on the laptops' behalf with the same contract 1.0 and
   `request_id`), or that direct sending from the laptops stays the method (the default).

**Employee performance system**
4. Its API address and the endpoint that receives the reports, for each environment.
5. The sign-in method and a key or token.
6. The format it expects (or confirmation that `bbtech.employee-performance/1` above is acceptable), which answers it
   gives for accepted, duplicate and refused reports, and the reporting period it wants (daily, weekly, monthly).
7. Written confirmation of the business purpose and whether employee **names** and **departments** may be sent to it
   (data protection). Without it, only employee IDs and figures are sent.

**Both**
8. If either service is on an internal network, which address and why (for the internal-service authorisation), and
   any firewall or allow-list entry needed on their side for the Hub's outgoing address.

Then, for each: add the connection, test it (a real test against the real system), save, and activate. A simulated test
is never reported as a live success.
