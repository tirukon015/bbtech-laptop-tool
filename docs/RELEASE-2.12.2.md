# Release 2.12.2 (2026-12-21)

Inspection Hub: the Dashboard shows the whole business workflow, from inspection to delivery, using what each
ITMS website reports. The Laptop Tool program is unchanged from 2.12.1 (see [RELEASE-2.12.1.md](RELEASE-2.12.1.md)
for its speed and Send to ITMS changes); only its version number is new.

## What changed in the Hub

- Dashboard card **Workflow** replaces "Workflow & QC". It counts laptops inspected, waiting to reach ITMS, received
  by ITMS, and then each stage ITMS reports up to Delivered. Each laptop is counted once per ITMS website.
- **ITMS submissions** has the column **Stage in ITMS**, with the QC channel: FC (Facebook & Carousell) or SHP (Shopee).
- A stage is shown only when the laptop's ITMS website reported it. Otherwise the Hub says **Stage not available**
  and why. Details and the list of stages: [API-CONNECTIONS.md](API-CONNECTIONS.md).
- The inspection work recorded on the USBs (Hardware, Software/QC states) is still under **Laptop status**.

## What ITMS needs

The ITMS website must have the address `POST /api/devices/requests/status` (ITMS repository, branch
`fix/hoststg-repair`). On 2026-12-21 only the Host STG installation has it. For a production ITMS without it the Hub
shows the laptops as received and the stage as not available; nothing breaks.

## Database

Migration `030_itms_downstream_status.sql`: adds `itms_stage`, `itms_channel`, `itms_stage_at`,
`itms_stage_checked_at`, `itms_stage_error` to `itms_submissions` and one index. No existing value changes; 2.12.1 runs
on the migrated database. Undo: `deploy/inspection-hub/rollback/030_itms_downstream_status.down.sql`.

## Tests

Hub test suite: 329 passed, 0 failed (4 new tests in `ItmsDownstreamStatusTests`, the Dashboard test updated).
The new tests use a stand-in ITMS; the same address was checked by hand on the deployed Host STG ITMS.

## Not code-signed

The Windows program is not code-signed (no certificate is available). Windows may show a SmartScreen warning.
