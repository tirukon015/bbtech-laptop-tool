-- 2.15.0 (traceability): one row per test attempt.
--
-- Until now the Hub held a laptop's tests only inside each sealed inspection (inspections.record -> 'tests'): the
-- latest result of each test, without the earlier attempts and without who did each one. From 2.15 the Laptop Tool
-- uploads every journal row as an event (POST /v2/laptops/test-events, docs/platform/TEST-EVENTS.md), and the Hub
-- keeps each one here. Older inspections are copied in by the backfill (origin BACKFILL_SEALED / BACKFILL_LEGACY).
--
-- Additive only: no existing table, row or column is changed. Rows here are never rewritten: the trigger below
-- allows only the three links that are decided after a row arrives (which laptop a held row belongs to, which
-- inspection it belongs to, which later row replaces a backfilled copy). The event as received stays in source_json.

CREATE TABLE test_attempts (
    attempt_id             bigserial PRIMARY KEY,
    event_id               uuid NOT NULL UNIQUE,            -- the tool's row id; makes a repeated upload harmless
    content_sha256         text NOT NULL CHECK (content_sha256 ~ '^[0-9a-f]{64}$'),

    -- Which laptop. laptop_id is null while the row is held: the tool could not verify the laptop's identity and
    -- the serial number does not point to exactly one laptop. The Hub never guesses.
    laptop_id              uuid REFERENCES laptops (laptop_id),
    identity_state         text NOT NULL CHECK (identity_state IN ('MATCHED', 'MATCHED_BY_SERIAL', 'HELD', 'ATTACHED_BY_ADMIN')),
    identity_key           text,
    identity_method        text NOT NULL DEFAULT '',
    serial_number          text NOT NULL DEFAULT '',
    system_uuid            text NOT NULL DEFAULT '',
    board_serial           text NOT NULL DEFAULT '',
    manufacturer           text NOT NULL DEFAULT '',
    model                  text NOT NULL DEFAULT '',

    -- What was tested.
    test_id                text NOT NULL,
    test_name              text NOT NULL DEFAULT '',
    kind                   text NOT NULL DEFAULT 'TEST',    -- TEST, REPAIR, QC_DECISION, SELECTION, LIFECYCLE, EVIDENCE
    category               text NOT NULL DEFAULT 'OTHER',   -- HARDWARE, SOFTWARE, QC, DELIVERY, CUSTOM, OTHER
    department             text NOT NULL DEFAULT '',
    department_code        text,
    status                 text NOT NULL,                   -- as recorded: PASS, FAIL, WARNING, SKIPPED, NOT_TESTED, COULD_NOT_CHECK, ...
    required               boolean,                         -- null = not known for this row (never assumed)
    skip_allowed           boolean,
    definition_version     integer,
    definitions_version    text,
    definitions_sha256     text,
    comment                text NOT NULL DEFAULT '',
    details                text NOT NULL DEFAULT '',

    -- Who. Names are kept as they were at the time (a snapshot), beside the employee reference or id.
    tester_employee_ref    text,
    tester_employee_id     text,
    tester_name            text,
    tester_department      text,
    tester_source          text NOT NULL DEFAULT '',        -- PER_TEST, SESSION_OPERATOR (tool); INSPECTION_OPERATOR, LEGACY_OPERATOR (backfill)
    attribution_level      text NOT NULL CHECK (attribution_level IN ('PER_TEST', 'SESSION_OPERATOR', 'INSPECTION_LEVEL')),
    operator_employee_id   text,
    operator_name          text,

    -- When. started_at is set only when the start was really measured, so a duration is shown only then.
    started_at             timestamptz,
    completed_at           timestamptz,
    time_source            text NOT NULL DEFAULT 'RECORDED' CHECK (time_source IN ('RECORDED', 'INSPECTION')),   -- INSPECTION: the test had no time of its own; the inspection's is used
    utc_offset_minutes     integer,

    -- Where it belongs.
    local_inspection_id    text,
    sealed_inspection_id   uuid,
    inspection_id          uuid,                            -- the sealed inspection it was copied from or belongs to, when known
    inspection_revision    integer,
    session_id             text,                            -- text: a UUID or "first-<row id>"
    session_number         integer,
    sequence               bigint,
    usb_registration_id    text,
    workstation_id         text,
    tool_version           text,

    origin                 text NOT NULL CHECK (origin IN ('LIVE', 'BACKFILL_JOURNAL', 'BACKFILL_CARRIER', 'BACKFILL_SEALED', 'BACKFILL_LEGACY')),
    source_ref             text NOT NULL DEFAULT '',        -- where the row came from: "usb:<registration>", "inspection:<id>/<revision>", "test_results:<record id>"
    received_from          text,                            -- the USB registration that uploaded it
    received_at            timestamptz NOT NULL DEFAULT now(),
    superseded_by_attempt  bigint REFERENCES test_attempts (attempt_id),   -- a backfilled copy that the tool later sent itself: kept, not counted
    source_json            jsonb                            -- the event as received (evidence only; nothing reads values from it)
);
CREATE INDEX ix_test_attempts_laptop ON test_attempts (laptop_id, test_id, completed_at);
CREATE INDEX ix_test_attempts_serial ON test_attempts (upper(btrim(serial_number))) WHERE serial_number <> '';
CREATE INDEX ix_test_attempts_tester_ref ON test_attempts (upper(tester_employee_ref), completed_at DESC) WHERE tester_employee_ref IS NOT NULL;
CREATE INDEX ix_test_attempts_tester_id ON test_attempts (upper(tester_employee_id), completed_at DESC) WHERE tester_employee_id IS NOT NULL;
CREATE INDEX ix_test_attempts_tester_name ON test_attempts (lower(tester_name), completed_at DESC) WHERE tester_name IS NOT NULL;
CREATE INDEX ix_test_attempts_completed ON test_attempts (completed_at DESC);
CREATE INDEX ix_test_attempts_received ON test_attempts (received_at DESC);
CREATE INDEX ix_test_attempts_held ON test_attempts (received_at DESC) WHERE laptop_id IS NULL;
CREATE INDEX ix_test_attempts_inspection ON test_attempts (inspection_id) WHERE inspection_id IS NOT NULL;
CREATE INDEX ix_test_attempts_session ON test_attempts (laptop_id, session_id);
CREATE INDEX ix_test_attempts_match ON test_attempts (laptop_id, test_id, completed_at, status) WHERE origin IN ('BACKFILL_SEALED', 'BACKFILL_LEGACY') AND superseded_by_attempt IS NULL;

CREATE FUNCTION test_attempts_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'test_attempts is append-only: a test record is never deleted';
    END IF;
    IF (to_jsonb(NEW) - 'laptop_id' - 'identity_state' - 'inspection_id' - 'inspection_revision' - 'superseded_by_attempt')
       IS DISTINCT FROM (to_jsonb(OLD) - 'laptop_id' - 'identity_state' - 'inspection_id' - 'inspection_revision' - 'superseded_by_attempt') THEN
        RAISE EXCEPTION 'test_attempts is append-only: a test record is never rewritten';
    END IF;
    IF OLD.laptop_id IS NOT NULL AND NEW.laptop_id IS DISTINCT FROM OLD.laptop_id THEN
        RAISE EXCEPTION 'test_attempts: a record that belongs to a laptop is never moved to another';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER test_attempts_append_only BEFORE UPDATE OR DELETE ON test_attempts FOR EACH ROW EXECUTE FUNCTION test_attempts_guard();

-- A deletion is an event of its own (deleted = true, its own event_id, deletes_event_id names the attempt). The
-- attempt row is not touched: whether an attempt was deleted on the laptop is read from here.
CREATE TABLE test_attempt_deletions (
    event_id           uuid PRIMARY KEY,
    deletes_event_id   uuid NOT NULL,
    content_sha256     text NOT NULL CHECK (content_sha256 ~ '^[0-9a-f]{64}$'),
    operator_employee_id text,
    operator_name      text,
    usb_registration_id text,
    received_from      text,
    received_at        timestamptz NOT NULL DEFAULT now(),
    source_json        jsonb
);
CREATE INDEX ix_test_attempt_deletions_target ON test_attempt_deletions (deletes_event_id);
CREATE FUNCTION traceability_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION '% is append-only', TG_TABLE_NAME;
END $$;
CREATE TRIGGER test_attempt_deletions_append_only BEFORE UPDATE OR DELETE ON test_attempt_deletions FOR EACH ROW EXECUTE FUNCTION traceability_append_only();

-- An event whose id is already stored with different content. The stored row is kept as it is; what arrived is
-- kept here so a person can compare. One row per different content, however often it is sent again.
CREATE TABLE test_attempt_conflicts (
    conflict_id        bigserial PRIMARY KEY,
    event_id           uuid NOT NULL,
    stored_sha256      text NOT NULL,
    received_sha256    text NOT NULL,
    received_from      text,
    first_received_at  timestamptz NOT NULL DEFAULT now(),
    last_received_at   timestamptz NOT NULL DEFAULT now(),
    times_received     integer NOT NULL DEFAULT 1,
    received_json      jsonb NOT NULL,
    UNIQUE (event_id, received_sha256)
);

-- Runs of the backfill, with their counts, and the rows a person should look at.
CREATE TABLE traceability_backfill_runs (
    run_id             bigserial PRIMARY KEY,
    started_at         timestamptz NOT NULL DEFAULT now(),
    finished_at        timestamptz,
    state              text NOT NULL DEFAULT 'RUNNING' CHECK (state IN ('RUNNING', 'PAUSED', 'FINISHED', 'FAILED')),
    started_by         text NOT NULL DEFAULT '',
    started_by_name    text NOT NULL DEFAULT '',
    -- where the next step continues: the last inspection revision and the last legacy row already handled
    cursor_inspection  uuid,
    cursor_revision    integer,
    sealed_done        boolean NOT NULL DEFAULT false,
    cursor_legacy      text,
    legacy_done        boolean NOT NULL DEFAULT false,
    inspections_read   bigint NOT NULL DEFAULT 0,
    legacy_rows_read   bigint NOT NULL DEFAULT 0,
    imported           bigint NOT NULL DEFAULT 0,
    already_present    bigint NOT NULL DEFAULT 0,
    duplicates         bigint NOT NULL DEFAULT 0,     -- the same result carried forward into a later revision or inspection
    covered_by_tool    bigint NOT NULL DEFAULT 0,     -- imported as a copy that a tool record already covers (not counted twice)
    missing_details    bigint NOT NULL DEFAULT 0,     -- a test without a time of its own
    missing_tester     bigint NOT NULL DEFAULT 0,     -- no per-test tester: the inspection's operator is shown instead, or nobody
    manual_review      bigint NOT NULL DEFAULT 0,
    last_error         text NOT NULL DEFAULT ''
);
CREATE TABLE traceability_backfill_items (
    item_id            bigserial PRIMARY KEY,
    run_id             bigint NOT NULL REFERENCES traceability_backfill_runs (run_id),
    kind               text NOT NULL CHECK (kind IN ('MISSING_DETAILS', 'MISSING_TESTER', 'MANUAL_REVIEW')),
    source_ref         text NOT NULL,
    test_id            text NOT NULL DEFAULT '',
    serial_number      text NOT NULL DEFAULT '',
    note               text NOT NULL DEFAULT ''
);
CREATE INDEX ix_traceability_backfill_items_run ON traceability_backfill_items (run_id, item_id);

-- Finding a laptop by its serial number whatever the case or spaces (search, and attaching a record by serial).
CREATE INDEX ix_laptops_serial_upper ON laptops (upper(btrim(serial_number))) WHERE serial_number <> '';

-- Finding an inspection by the laptop's system UUID or board serial number (search of Laptop Traceability).
CREATE INDEX ix_inspections_system_uuid ON inspections (upper(record -> 'laptop' ->> 'system_uuid')) WHERE is_latest AND record -> 'laptop' ->> 'system_uuid' IS NOT NULL;
CREATE INDEX ix_inspections_board_serial ON inspections (upper(record -> 'laptop' ->> 'board_serial')) WHERE is_latest AND record -> 'laptop' ->> 'board_serial' IS NOT NULL;
