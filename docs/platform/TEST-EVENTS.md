# Test events: every test attempt, Laptop Tool to Inspection Hub (`bbtech-test-events/1`)

Since Laptop Tool 2.15.0. This is the wire format as the tool sends it. The JSON examples are in
`tests/fixtures/test-events/`; the tool's tests (`tests/BBTech.Core.Tests/TestEventTests.cs`) build exactly these
files, and the Hub's tests read the same files.

## Differences from contract v1

Read these first. Each one is a place where the tool sends something else than the contract file said, with the reason.

1. **A deletion is an event of its own.** The journal keeps a deleted row with its content and a mark. The tool sends
   the attempt as it was recorded (`deleted: false`, `event_id` = the row's id) and a second event with
   `deleted: true`, an `event_id` of its own (derived from the row's id, the same on every USB) and
   `deletes_event_id` = the attempt's `event_id`. Reason: the attempt may have been uploaded before it was deleted, and
   the same `event_id` with other content would be a CONFLICT. The Hub applies a deletion by marking the attempt named
   in `deletes_event_id`; it never rewrites the attempt.
2. **`content_sha256` (added).** SHA-256 of the canonical JSON of the fields that are the attempt itself (list below).
   The same row sent by another USB, later, or after the laptop's history was restored has the same `event_id` and the
   same `content_sha256`, while `origin`, `sequence`, `tool_version`, `usb_registration_id`, `workstation_id`,
   `utc_offset_minutes`, `local_inspection_id` and the definition fields may differ. **The Hub must decide
   "already present" or CONFLICT by `event_id` + `content_sha256`, not by comparing the whole event.**
3. **`operator` (added).** `{ "employee_id", "name" }` of the operator signed in on the USB when the row was saved,
   always sent, beside `tester`. With `tester_source: "PER_TEST"` the tester is another person than the operator.
4. **`session_id` is a text, not always a UUID.** It is the same value the work events (`/v2/laptops/work-events`)
   carry: a UUID for an inspection started with "Save as new inspection", and `first-<row id>` for a laptop's first
   inspection.
5. **`completed_at` can be null**, only for a row whose status is `TESTING` or `NOT_TESTED` (a test that was started
   and not finished). Such a row has `started_at`.
6. **`sealed_inspection_id` is filled only on the row that closes an inspection** (`LC_HARDWARE_SAVED`, the Final QC
   decision): the sealed record has that row's id. For an ordinary attempt the tool does not store which sealed
   record it went into, so it is null. The Hub can relate attempts to a sealed inspection by laptop, `session_id`
   and `sequence`.
7. **`required`, `skip_allowed`, `definition_version`, `definitions_version`, `definitions_sha256` and
   `department_code` are filled only for `origin: "LIVE"`.** The journal does not hold them (its own `Required` flag
   is a constant for these rows). For a row recorded now, the definitions in force now are the truth; for an older
   row today's definitions are not put in their place, so the fields are null.
8. **`tester.employee_ref` for `PER_TEST` holds what the journal holds**: the employee's Hub reference, or the
   employee id when the person had no reference at the time. `tester.employee_id` is then null. The journal keeps one
   value and does not say which of the two it is.
9. **`laptop.identity_key` is null when `identity_method` is `UNVERIFIED`** (no usable serial or UUID). The other
   laptop fields are still sent.
10. **Status `NA` is never sent.** The tool has no "not applicable" result (see below).
11. **A USB that is not registered with the Hub queues nothing.** The rows stay in the laptop's journal and are sent
    as `BACKFILL_JOURNAL` when a registered USB meets the laptop.

## Request

`POST /v2/laptops/test-events`, the same headers as every `/v2` upload of a USB (`X-BBTech-Api-Key`,
`X-BBTech-Computer` ...). At most 200 events per request, oldest first; the tool goes on with further requests until
nothing waits (at most 30 requests in one sync pass, the rest at the next).

```
{ "format": "bbtech-test-events/1", "events": [ <event>, ... ] }
```

### Event

| Field | Type | Meaning |
| --- | --- | --- |
| `event_id` | uuid (lower case, dashed) | The journal row's id (`TestResultId`). For a deletion event: an id derived from it. The idempotency key. |
| `content_sha256` | 64 hex | See above. |
| `deleted` | bool | True only on a deletion event. |
| `deletes_event_id` | uuid or null | On a deletion event: the attempt that was deleted. |
| `laptop` | object | `identity_key`, `identity_method` (`SERIAL`, `SYSTEM_UUID`, `BOARD`, `UNVERIFIED`), `serial_number`, `system_uuid`, `board_serial`, `manufacturer`, `model`: as a sealed inspection of the laptop describes it. A value the laptop does not report is null. |
| `local_inspection_id` | text or null | The journal's `InspectionId`. Null for rows restored from the USB's carried copy. |
| `sealed_inspection_id` | uuid or null | See difference 6. |
| `session_id`, `session_number` | text, int, or null | The inspection (work session) of the laptop the row belongs to, counted from 1. |
| `test_id`, `test_name` | text | As recorded. A repair note has `test_id` `Repair:<test id>`. |
| `kind` | text | `TEST`, `REPAIR`, `QC_DECISION` (`QC_DECISION`, `QC_DELIVERY_FINAL`, `LC_QC_RETURN`), `SELECTION` (`LC_TEST_SELECTION`), `LIFECYCLE` (handovers, transfers, inspection saved, new inspection), `EVIDENCE` (hardware snapshot, hardware changed, issue report, sales channel). From the journal's own id classes. |
| `category` | text | `HARDWARE`, `SOFTWARE`, `QC`, `DELIVERY`, `CUSTOM` (a test created on the laptop), `OTHER` (everything that is not a test). A repair note has the category of its test. |
| `department`, `department_code` | text or null | The department the row was recorded for. The code only for `LIVE`. |
| `status` | text | `PASS`, `FAIL`, `WARNING`, `SKIPPED`, `NOT_TESTED`, `COULD_NOT_CHECK`, `TESTING`. As recorded, never changed. |
| `required`, `skip_allowed` | bool or null | See difference 7. |
| `definition_version` | int or null | Version of the test's definition. |
| `definitions_version`, `definitions_sha256` | text or null | The definition set in force. |
| `comment`, `details` | text or null | As recorded; an empty text is sent as null. `details` keeps the journal's own lines (`performed_by=`, `category=GENERAL`, the selected test list, a snapshot's JSON). |
| `tester` | object | `employee_ref`, `employee_id`, `name`, `department`. The name as it was recorded then; never looked up again in today's employee list. |
| `tester_source` | text | `PER_TEST`: the row names its employee (`performed_by=`). `SESSION_OPERATOR`: it does not, and `tester` is the signed-in operator. |
| `operator` | object | `employee_id`, `name` of the signed-in operator. |
| `started_at` | UTC `yyyy-MM-ddTHH:mm:ssZ` or null | Only a measured start. See below. |
| `completed_at` | UTC or null | When the result was saved. |
| `utc_offset_minutes` | int | The offset of the computer that built the event, at that moment. |
| `sequence` | int | Position of the row in this laptop's journal, from 1. Rises with time within one journal; another journal of the same laptop (after Windows was installed again) may number differently. |
| `tool_version`, `usb_registration_id`, `workstation_id` | text or null | The sending tool, USB (`BBT-USB-0007`) and computer. |
| `origin` | text | `LIVE`, `BACKFILL_JOURNAL`, `BACKFILL_CARRIER`. |

Fields of `content_sha256`, as one object with exactly these keys, written as canonical JSON (keys sorted, no spaces,
UTF-8): `event_id`, `deleted`, `deletes_event_id`, `test_id`, `test_name`, `status`, `department`, `comment`,
`details`, `tester`, `tester_source`, `operator`, `started_at`, `completed_at`.

### Start time

Until 2.15.0 a row was saved in one step and its start and end were the same moment, so nothing was known about the
beginning. `started_at` is sent only when the journal holds a start earlier than the end:

- From 2.15.0, a test run in a test window (every Hardware, Software and QC test started from a test list, a test
  created on the laptop, and the delivery checks) records the moment its window opened.
- Not measured, so null: Windows and Office activation recorded with the buttons on the Software screen, software
  package installation results, the Windows installation record, repair notes, decisions, handovers, selections and
  every other record that is not a test window. Also every row recorded before 2.15.0.

How a result is decided did not change; the start time is stored beside it and read by nothing else.

### Not applicable

The tool has no "not applicable" or "hardware not present" result. Its results are PASS, FAIL, WARNING, SKIPPED,
COULD NOT CHECK, NOT TESTED and TESTING. The nearest thing is SKIPPED on a test whose definition has
`skip_allowed: true` (hardware the laptop may not have, for example no headphone jack). `NA` is never sent.

## Answer

```
200 { "accepted": n, "already_present": n, "rejected": [ { "event_id": uuid, "code": "CONFLICT"|"INVALID", "reason": "..." } ] }
```

- The tool takes an event as sent only when the answer accounts for every event of the request:
  `accepted + already_present` must equal the number of events that are not listed in `rejected`. If it does not,
  nothing of that request is taken as sent, and it is sent again after ten minutes.
- An event listed in `rejected` is kept on the USB with the code and reason, shown in the sync status, and not sent
  again by itself.
- `404` or `405`: a Hub without this route. Not an error. The tool remembers it for one hour, sends nothing in that
  time, shows nothing, and then asks again.
- `400`, `413`, `422` for a whole request: the tool sends smaller requests to find the event at fault and keeps that
  one as rejected (`INVALID`).
- `401`, `403`, `428`: about the USB, not the events. Everything stays queued.
- Anything else, or no answer: everything stays queued; after a `5xx` the tool waits ten minutes.

None of this can fail or delay the rest of the sync: the upload runs last, and its outcome is reported separately
from the sync's errors.

## On the USB

`BBTech Data/platform/test-events/`:

- `pending/<completed>_<sequence>_<event id>.json`: one file per waiting event.
- `sent/<hash of the laptop's device id>.json`: per laptop, the event ids the Hub has, each with the `content_sha256`
  that was sent. If this file is lost the events are offered again and the Hub answers `already_present`.
- `rejected/r_<event id>.json`: the event, the Hub's code and reason, and when.
- `state.json`: why the upload waits and until when.

Every file is written in one step (temporary file, then replace).

## When events are queued

- **Live**: when a result or any other journal row is saved, and when a row is deleted.
- **Backfill**: every time the tool meets a laptop, the rows of its journal that the Hub does not have yet are queued
  as `BACKFILL_JOURNAL`; rows that came back from the USB's carried copy at that moment (`carry/<fingerprint>.dat`)
  as `BACKFILL_CARRIER`. A carried copy can only be read at its own laptop, so a laptop is backfilled when it is on
  the bench again.

## Example files

| File | Shows |
| --- | --- |
| `normal-attempt.json` | One attempt by the signed-in operator, with a measured start. |
| `repeated-three-attempts.json` | One test three times: PASS, FAIL, PASS by three testers (`PER_TEST`). |
| `repair-row.json` | A repair note. |
| `selection-row.json` | The selected test list (`LC_TEST_SELECTION`). |
| `skipped-test.json` | A skipped test. |
| `deleted-row.json` | A deleted row: the attempt and its deletion event. |
| `backfilled-row.json` | Two older rows, one from the journal and one from the USB's carried copy. |
| `response-accepted.json` | The Hub's answer when everything was new. |
| `response-partial.json` | The Hub's answer to `repeated-three-attempts.json`: one new, one already present, one CONFLICT. |
