# Release 2.9.0: one integration platform for ITMS and employee performance

Details: [INTEGRATIONS.md](INTEGRATIONS.md).

## What is new

* **System Settings, Connections** in four sections: ITMS (laptop inspection submission), Employee performance
  (reporting), Cloud services, Custom integrations. Each card shows the name, service, environment, address, status,
  last test and whether it is enabled, with Edit, Test, Activate or Deactivate, and View activity.
* **Six-step guide** for a new connection: type; name and address; sign-in; a real test; save; activate. A test never
  switches anything on, and an unsaved draft cannot be used anywhere.
* **Several connections per service**, each with a permanent connection ID and its own key, environment and history.
  Archive keeps all history.
* **Employee performance reporting** (new service type): per-employee figures from the Performance page for a closed day,
  week or month, sent on a schedule or on request, with an idempotency key; corrections as new revisions. Names and
  departments only when switched on for that connection. Format `bbtech.employee-performance/1`.
* **Delivery queues** for ITMS (relay) and performance: Pending, Processing, Retry scheduled, Failed, Successful,
  Cancelled; bounded retries with increasing waits; no retry of a refusal; retry and cancel by a Super Admin, audited;
  every attempt recorded with its connection and environment.
* **Routing**: USB, then group, then default, for both ITMS paths; an optional backup in the same environment, used only
  after attempts that certainly never arrived. No broadcast to several systems; no move from production to staging.
* **Address guard**: https only; this server, private networks, Tailscale, link-local and cloud metadata addresses are
  refused when saved and again when connecting (after name resolution); redirects are not followed. A legitimate
  internal service can be authorised per connection by a Super Admin with a reason.
* **Reconciliation**: the relay does not send a laptop that ITMS already received by direct sending.
* **Server-side permission**: every Connections and API & Environments form is Super Admin only on the server.

## Unchanged

* Direct ITMS submission from the laptops (default path), the ITMS contract 1.0, per-USB ITMS permission, USB groups,
  sync, QC, offline work, the performance figures and all existing API contracts. The Laptop Tool is unchanged.
* Existing relay queue rows keep their state.

## Database

Migration `026_integration_platform` (additive; 2.8.0 runs on the migrated database). Tested undo:
`deploy/inspection-hub/rollback/026_integration_platform.down.sql`.

## Not switched on

No real integration is enabled by this release. Production keeps its one unconfigured ITMS default connection,
switched off, and direct sending. Section 8 of INTEGRATIONS.md lists the details needed from ITMS and from the
employee performance system's owner.

## Tests

Hub suite: 299 tests (36 new: address guard including a real socket and redirect, several connections, environments,
routing by USB, group and default through the relay, backup rules, bounded retries, refusals, retry and cancel,
reconciliation, performance payload against the Performance page, names off by default, scheduling without
duplicates, answers 2xx/409/401/422/503/timeout/refused, every new page with no key in it, Super Admin enforcement,
migration undo and reapply).
