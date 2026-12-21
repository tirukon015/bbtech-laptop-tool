# Laptop inspection history, traceability and accountability (Hub 2.15.0)

This document describes what the Inspection Hub stores about every test of every laptop, where each value comes
from, what is known and not known for older inspections, and how to run and undo the backfill. The wire format
the Laptop Tool uses is described in [TEST-EVENTS.md](TEST-EVENTS.md); this document is the Hub's side of it.

Nothing here changes how inspections are sealed, uploaded or sent to ITMS.

## Who owns what

| Data | Owner | Where the Hub gets it | Can the Hub change it? |
|---|---|---|---|
| Every attempt of every test: result, tester, times, remarks, session | Hub | Laptop Tool upload (`POST /v2/laptops/test-events`), backfill of sealed inspections | Stored once, never rewritten |
| Hardware identity read from the laptop (serial number, system UUID, board serial) | Hub | Sealed inspections and test records | No |
| Stock ID, ITMS laptop ID, ITMS stage, channel, inspection reviews, Final Testing rounds, Final QC decisions, stage changes, shipment state | ITMS | Asked from ITMS (`POST /api/devices/traceability`), stored as a snapshot | No. The Hub shows it, with the time it was fetched |
| Brand and model | Both hold a value | Hub: from the hardware. ITMS: typed in | Neither is changed. Differences are shown side by side |

The Hub never writes into ITMS laptop data. The only thing it can send is a reference (a short note with a link
back to the Hub record), and only when a Super Admin confirms it on a page that shows exactly what will be sent
and to which website and environment.

## Data model (migrations 035 and 036)

Migration `035_test_attempts.sql`:

- `test_attempts`: one row per attempt of one test on one laptop. Key fields: `event_id` (unique, made by the
  Laptop Tool), `content_sha256`, `laptop_id` (empty while a record is held), `identity_state`, the laptop
  identity as sent, `test_id`, `test_name`, `kind`, `category`, `status`, `required`, `skip_allowed`, the
  definition set version, `comment`, `details`, the tester (`tester_name`, `tester_employee_ref`,
  `tester_employee_id`, `tester_department`, `tester_source`, `attribution_level`), the operator of the session,
  `started_at`, `completed_at`, `time_source`, `session_id`, `session_number`, `inspection_id`, `origin`,
  `usb_registration_id`, `received_from`, `received_at`, `superseded_by_attempt` and `source_json` (the record
  exactly as received).
  A trigger refuses every `DELETE` and every `UPDATE` except: attaching a held record to a laptop, linking it to
  its sealed inspection, and marking a backfill copy as superseded. A record that belongs to a laptop can never
  be moved to another laptop.
- `test_attempt_deletions`: a deletion on the laptop arrives as an event of its own. The attempt row stays as it
  was; the page shows it as "deleted on the laptop" and leaves it out of the latest result.
- `test_attempt_conflicts`: an event whose id is already stored with other content. The stored row is kept, the
  later content is kept here (once per different content, with a counter), and the tool is answered `CONFLICT`.
- `traceability_backfill_runs`, `traceability_backfill_items`: every backfill run with its counters and the rows
  that need a look.

Migration `036_itms_traceability.sql`:

- `itms_laptop_links`: which ITMS laptop a Hub laptop is, per connection, and how that was established
  (`REQUEST_ID`, `SERIAL`, `MANUAL` with the administrator's name).
- `itms_history_snapshots` with `itms_snapshot_reviews`, `itms_snapshot_rounds`, `itms_snapshot_round_items`,
  `itms_snapshot_events`, `itms_snapshot_stage_changes`, `itms_snapshot_references` and
  `itms_unregistered_requests`: each different answer of ITMS, as received (`answer` holds the JSON), with
  `fetched_at`, `last_fetched_at`, its SHA-256, the connection and its environment. An identical answer is not
  stored twice; only `last_fetched_at` moves. Earlier snapshots are kept.
- `correction_events`: append-only. A recorded resolution of a difference, or a held record attached by an
  administrator. Neither changes a stored value.
- `traceability_sync_log`: every upload of test records, backfill step, ITMS question and reference, with time,
  who or what started it, result, error category and the hash of the answer. Never a key or an address.
- `hub_references_sent`: references sent to ITMS, unique per laptop, connection, ITMS laptop and content.
- Five columns on `integrations` for the scheduled refresh (`trace_refresh_enabled`, default off,
  `trace_refresh_minutes`, `trace_refresh_last_at`, `trace_refresh_failures`, `trace_refresh_not_before`).

Both migrations only add. No existing table loses a row or a column.

## Receiving test records from the Laptop Tool

`POST /v2/laptops/test-events`, authenticated with the USB's key like every `/v2` upload. The body is
`{"format":"bbtech-test-events/1","events":[...]}` with at most 200 events and at most 4 MB.

For every event the Hub decides one of three things and answers
`{"accepted": n, "already_present": n, "rejected": [{"event_id", "code", "reason"}]}`:

- **Stored** (counted in `accepted`).
- **Already present**: the same `event_id` with the same `content_sha256`. Nothing is written. A row sent by
  another USB or with another origin has the same content hash, so it is recognised.
- **Rejected**, one bad event never fails the others:
  - `CONFLICT`: the `event_id` is stored with other content.
  - `INVALID`: a field is missing or impossible, the status is not a known one, the time is more than a day in
    the future, neither a start nor a completion time is given, the origin is one only the Hub may write, or
    `content_sha256` is not the hash of the content. The Hub computes the hash with the tool's own function.

Whole requests are refused with 400 (wrong format, not JSON), 413 (more than 200 events or too large) and 401
(no valid USB key). The tool splits and retries as TEST-EVENTS.md describes.

### A laptop whose identity was not verified

An event can arrive with `laptop.identity_key` empty (the tool could not derive a verified identity). The Hub
**keeps** such a record and never guesses:

1. If exactly one laptop in the Hub has the same serial number (ignoring case and spaces) and the manufacturer in
   the record does not contradict that laptop, the record is attached to it and marked `MATCHED_BY_SERIAL`.
2. Otherwise it is stored with no laptop and marked `HELD`. It appears on **Laptop Traceability > Held records**
   with the reason (no laptop with this serial number, several laptops with it, manufacturer differs, no serial
   number).
3. A Super Admin can attach a held record to a laptop with a written reason. That is stored as a correction event
   and the record is marked `ATTACHED_BY_ADMIN`. "Check again" attaches the held records that have become
   unambiguous since they arrived.

No laptop is ever created from an unverified record.

## Backfill of older inspections

The Hub already holds every sealed inspection. The backfill copies their test results into `test_attempts` so
that old and new laptops are read the same way. It is started by a Super Admin on **Laptop Traceability >
Backfill** and works in steps with a time budget; a paused run continues from its position when the button is
pressed again. Running it again is safe: every row has an id derived from its content, so a second run finds
every row already present and reports the same totals.

What the report counts: inspections read, rows imported, rows already present, duplicates (the same result
carried forward into a later inspection of the same laptop: same test, same completion time, same status), rows
without details, rows without a tester of their own, and rows needing a look. The report can be downloaded as
CSV.

When the Laptop Tool later uploads its own journal for a laptop, its records are more complete than the copies.
A backfill copy with the same laptop, test, completion time and status is then marked as superseded by the
tool's record and no longer counted. Nothing is deleted.

### What is and is not known for older inspections

- **Earlier attempts.** A sealed inspection holds only the last result of each test. If a test failed, was
  repaired and passed inside one inspection before 2.15, the Hub received only the pass. Earlier attempts appear
  only when a later sealed inspection of the same laptop holds a different result, or when the USB that did the
  work still has its journal and uploads it (origin `BACKFILL_JOURNAL` or `BACKFILL_CARRIER`).
- **Who did each test.** Known per test only when the row names its tester (`performed_by=` in its details).
  Otherwise the Hub shows the operator of the inspection and says "Inspection level" beside the name. It does
  not present an inspection's operator as the person who did each test.
- **Start time and duration.** Shown only when a start was really recorded. Otherwise "Not Recorded".
- **Time of a test without a time of its own.** The inspection's completion time is used and marked "time of the
  inspection".
- **Which tests were expected.** Known when the inspection has a test selection row or names a definition set
  version the Hub still holds. Otherwise the page says the expected tests are not known; it does not list
  today's mandatory tests as missing from an old inspection.
- **Required, skip allowed, definition version** are empty for backfilled rows. They are not filled in from
  today's definitions.

## Pages

- **Laptop Traceability** (`/dashboard/trace`): search by serial number, system UUID, board serial, Hub laptop
  id, and, after ITMS was asked at least once, Stock ID or ITMS laptop ID. An exact identifier opens the laptop.
  Part of a serial number or a model name only lists candidates.
- **Laptop history** (`/dashboard/trace/{laptop}`): overview with counts, every attempt with its number, tester,
  attribution level, times and source, hardware, tests without a record, QC accountability, timeline, the ITMS
  panel, references sent and the log of exchanges. Filters by result, tester, category and date. CSV export.
- **Test record** (`/dashboard/trace/record/{id}`): one record with the JSON as received.
- **Employee Activity** (`/dashboard/employee-activity`): what a person recorded, found by employee id, Hub
  reference or name, with every name the records were written under. Totals are plain counts and are not a
  rating. CSV export.

Counting rules, the same on every page: only **Pass** is a pass. Fail, Warning, Not tested, Skipped, Could not
check, N/A and Pending are each shown as themselves and are never added to Pass. A repair row counts as an
attempt of the test it repairs. A deleted attempt keeps its number and is left out of the latest result.

"Tests without a record" means only that the Hub received no record. The Hub cannot tell a test that was never
performed from one that was performed and never saved, and the page says so.

Reading needs a signed-in administrator. Everything that changes something or asks ITMS (refresh, link by Stock
ID, record a resolution, send a reference, attach a held record, start the backfill, switch the scheduled
refresh) is a form under `/dashboard/trace/` or `/dashboard/connect/` and needs a Super Admin; a refused attempt
is written to the audit log.

## ITMS history

The Hub asks ITMS about a laptop only through a connection that laptop was submitted through, or through a
connection on which a Super Admin linked it by Stock ID. It sends the identifiers it has (ITMS laptop ID once
known, otherwise the request ids of its submissions and its serial number) and never a model name. From the
answer it accepts only a laptop that matches by request id, by serial number, by the Stock ID an administrator
entered, or by an existing link.

Differences are shown, not resolved: a different serial number is a **Conflict**, a different brand or model is
**Different**. A Super Admin can record what was found (Hub correct, ITMS correct, both valid, unresolved) with a
note. That writes a correction event; both values stay as they are.

ITMS people are ITMS users. The Hub shows their names as ITMS gives them and does not match them to Hub
employees.

Scheduled refresh is **off** for every connection. A Super Admin can switch it on per connection on the
connection's page with an interval between 30 minutes and 7 days. One round asks about at most 20 laptops per
connection, oldest answer first, only reads, and waits longer after each failure.

### Sending a reference

On a laptop's page a Super Admin can prepare a reference (kind, title, note). The confirmation page shows the
ITMS website, its environment, the ITMS laptop and the exact content. On confirmation the Hub posts it to
`/api/devices/traceability/references` of that connection. It is refused when the connection's environment is
not the one that was shown, when the laptop is not linked to that ITMS laptop, or when the connection is
switched off. The same reference is never sent twice: a repeat reuses the stored reference id and ITMS answers
that it has it.

## Rollback

Switch `current` back to the previous release and restart. The previous release runs on the migrated database:
it does not read the new tables. USBs on 2.15 then get 404 from `/v2/laptops/test-events`, keep their records
and send them when the Hub has the address again.

To remove the additions as well, in this order:

1. `deploy/inspection-hub/rollback/036_itms_traceability.down.sql`
2. `deploy/inspection-hub/rollback/035_test_attempts.down.sql`

They drop only what 035 and 036 created. Sealed inspections, laptops, submissions, USBs and the audit log are
untouched. The test records received from Laptop Tools are dropped with their table; the USBs that sent them
consider them delivered and will not send them again, so take a dump of `test_attempts`,
`test_attempt_deletions` and `test_attempt_conflicts` first if the feature is to come back.
