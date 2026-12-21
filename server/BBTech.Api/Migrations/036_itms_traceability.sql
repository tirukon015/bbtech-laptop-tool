-- 2.15.0 (traceability): what ITMS knows about a laptop, kept beside the Hub's own records.
--
-- ITMS stays the owner of its data (laptop ID, Stock ID, stage, review decisions, Final Testing rounds, stage
-- changes). The Hub asks for it (POST /api/devices/traceability), stores each answer as it was and shows it next
-- to its own records. Nothing here overwrites a Hub value, and nothing here is sent back except the references an
-- administrator sends on purpose (hub_references_sent).
--
-- Additive only. The answers are stored in columns and child rows; the JSON is kept only as evidence of the answer.

-- Which ITMS laptop a Hub laptop is, per ITMS connection, and how that was established.
CREATE TABLE itms_laptop_links (
    link_id            bigserial PRIMARY KEY,
    laptop_id          uuid NOT NULL REFERENCES laptops (laptop_id),
    integration_code   text NOT NULL,                  -- the ITMS connection the answer came from (never another one)
    device_id          uuid NOT NULL,                  -- the ITMS laptop ID
    stock_id           text NOT NULL DEFAULT '',
    matched_by         text NOT NULL CHECK (matched_by IN ('REQUEST_ID', 'SERIAL', 'MANUAL')),
    linked_by          text NOT NULL DEFAULT '',       -- the administrator, for MANUAL
    first_linked_at    timestamptz NOT NULL DEFAULT now(),
    last_confirmed_at  timestamptz NOT NULL DEFAULT now(),
    UNIQUE (laptop_id, integration_code, device_id)
);
CREATE INDEX ix_itms_laptop_links_device ON itms_laptop_links (device_id);
CREATE INDEX ix_itms_laptop_links_stock ON itms_laptop_links (upper(stock_id)) WHERE stock_id <> '';

-- One row per answer that differed from the one before it. An answer identical to the latest one is not stored
-- again: it is noted in traceability_sync_log with its hash, and last_fetched_at moves.
CREATE TABLE itms_history_snapshots (
    snapshot_id        bigserial PRIMARY KEY,
    laptop_id          uuid NOT NULL REFERENCES laptops (laptop_id),
    integration_code   text NOT NULL,
    environment        text NOT NULL DEFAULT '',
    device_id          uuid NOT NULL,
    is_latest          boolean NOT NULL DEFAULT true,
    sha256             text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    fetched_at         timestamptz NOT NULL DEFAULT now(),
    last_fetched_at    timestamptz NOT NULL DEFAULT now(),
    fetched_by         text NOT NULL DEFAULT '',       -- the administrator, or '' for the scheduled refresh
    trigger            text NOT NULL DEFAULT 'MANUAL' CHECK (trigger IN ('MANUAL', 'SCHEDULED')),
    itms_generated_at  timestamptz,
    stock_id           text NOT NULL DEFAULT '',
    hw_serial          text,
    system_uuid        text,
    board_serial       text,
    device_name        text NOT NULL DEFAULT '',
    model_number       text NOT NULL DEFAULT '',
    brand              text,
    model              text,
    itms_stage         text NOT NULL DEFAULT '',
    lifecycle_stage    text,
    channel            text,
    registered_at      timestamptz,
    updated_at         timestamptz,
    removed            boolean NOT NULL DEFAULT false,
    final_qc_required  boolean,
    final_qc_approved  boolean,
    shipment_status    text NOT NULL DEFAULT '',
    answer             jsonb NOT NULL                  -- this laptop's part of the answer, as received
);
CREATE UNIQUE INDEX ux_itms_history_latest ON itms_history_snapshots (laptop_id, integration_code, device_id) WHERE is_latest;
CREATE INDEX ix_itms_history_laptop ON itms_history_snapshots (laptop_id, fetched_at DESC);

-- Initial QC in ITMS: the review of each inspection the Laptop Tool sent.
CREATE TABLE itms_snapshot_reviews (
    snapshot_id        bigint NOT NULL REFERENCES itms_history_snapshots (snapshot_id) ON DELETE CASCADE,
    ordinal            integer NOT NULL,
    request_id         uuid,
    request_no         text NOT NULL DEFAULT '',
    received_at        timestamptz,
    registered_from    boolean,
    overall_result     text NOT NULL DEFAULT '',
    tested_by          text NOT NULL DEFAULT '',       -- free text name as the tool sent it
    queue_status       text NOT NULL DEFAULT '',
    decision           text,
    decided_by_id      text,
    decided_by_name    text,
    decided_at         timestamptz,
    rejection_reason   text NOT NULL DEFAULT '',
    PRIMARY KEY (snapshot_id, ordinal)
);

-- Final Testing rounds in ITMS, with the Final QC decision of each.
CREATE TABLE itms_snapshot_rounds (
    snapshot_id        bigint NOT NULL REFERENCES itms_history_snapshots (snapshot_id) ON DELETE CASCADE,
    ordinal            integer NOT NULL,
    check_id           text NOT NULL DEFAULT '',
    round_no           integer,
    status             text NOT NULL DEFAULT '',
    source             text NOT NULL DEFAULT '',
    tool_record_id     text,
    started_at         timestamptz,
    started_by_id      text,
    started_by_name    text,
    assigned_tester_id text,
    assigned_tester_name text,
    assigned_approver_id text,
    assigned_approver_name text,
    result             text,
    tested_by_id       text,
    tested_by_name     text,
    tested_at          timestamptz,
    tool_tested_at     timestamptz,
    notes              text NOT NULL DEFAULT '',
    issues             text NOT NULL DEFAULT '',
    qc_decision        text,
    qc_by_id           text,
    qc_by_name         text,
    qc_at              timestamptz,
    qc_notes           text NOT NULL DEFAULT '',
    return_stage       text,
    returned_by_id     text,
    returned_by_name   text,
    returned_at        timestamptz,
    closed_reason      text,
    PRIMARY KEY (snapshot_id, ordinal)
);
CREATE TABLE itms_snapshot_round_items (
    snapshot_id        bigint NOT NULL,
    round_ordinal      integer NOT NULL,
    ordinal            integer NOT NULL,
    item_key           text NOT NULL,
    label              text NOT NULL DEFAULT '',
    item_group         text NOT NULL DEFAULT '',
    allow_na           boolean,
    answer             text,                           -- pass, fail, not_tested, na; null = no answer recorded
    remark             text,
    PRIMARY KEY (snapshot_id, round_ordinal, ordinal),
    FOREIGN KEY (snapshot_id, round_ordinal) REFERENCES itms_snapshot_rounds (snapshot_id, ordinal) ON DELETE CASCADE
);
CREATE TABLE itms_snapshot_events (
    snapshot_id        bigint NOT NULL REFERENCES itms_history_snapshots (snapshot_id) ON DELETE CASCADE,
    ordinal            integer NOT NULL,
    itms_event_id      text NOT NULL DEFAULT '',
    event              text NOT NULL DEFAULT '',
    at                 timestamptz,
    actor_id           text,
    actor_name         text,
    old_value          text,
    new_value          text,
    reason             text,
    check_id           text,
    PRIMARY KEY (snapshot_id, ordinal)
);
CREATE TABLE itms_snapshot_stage_changes (
    snapshot_id        bigint NOT NULL REFERENCES itms_history_snapshots (snapshot_id) ON DELETE CASCADE,
    ordinal            integer NOT NULL,
    itms_change_id     text NOT NULL DEFAULT '',
    from_stage         text,
    to_stage           text,
    changed_by_id      text,
    changed_by_name    text,
    at                 timestamptz,
    PRIMARY KEY (snapshot_id, ordinal)
);
CREATE TABLE itms_snapshot_references (
    snapshot_id        bigint NOT NULL REFERENCES itms_history_snapshots (snapshot_id) ON DELETE CASCADE,
    ordinal            integer NOT NULL,
    reference_id       text NOT NULL DEFAULT '',
    kind               text NOT NULL DEFAULT '',
    title              text NOT NULL DEFAULT '',
    received_at        timestamptz,
    PRIMARY KEY (snapshot_id, ordinal)
);
-- Inspections ITMS received but has not registered as a laptop yet (waiting in its review queue, or rejected).
-- The latest answer per request; every answer is noted in traceability_sync_log.
CREATE TABLE itms_unregistered_requests (
    laptop_id          uuid NOT NULL REFERENCES laptops (laptop_id),
    integration_code   text NOT NULL,
    request_id         uuid NOT NULL,
    received_at        timestamptz,
    queue_status       text NOT NULL DEFAULT '',
    decision           text,
    decided_by_id      text,
    decided_by_name    text,
    decided_at         timestamptz,
    rejection_reason   text NOT NULL DEFAULT '',
    fetched_at         timestamptz NOT NULL DEFAULT now(),
    still_unregistered boolean NOT NULL DEFAULT true,   -- false once a later answer no longer lists it
    PRIMARY KEY (laptop_id, integration_code, request_id)
);
CREATE INDEX ix_itms_snapshot_rounds_tester ON itms_snapshot_rounds (lower(tested_by_name));
CREATE INDEX ix_itms_snapshot_rounds_qc ON itms_snapshot_rounds (lower(qc_by_name));
CREATE INDEX ix_itms_snapshot_reviews_decider ON itms_snapshot_reviews (lower(decided_by_name));

-- A person's recorded decision about two values that disagree (for example the serial number in the Hub and in
-- ITMS), or about a held test record. It records the decision; it changes neither value.
CREATE TABLE correction_events (
    correction_id      bigserial PRIMARY KEY,
    laptop_id          uuid REFERENCES laptops (laptop_id),
    kind               text NOT NULL CHECK (kind IN ('CONFLICT_RESOLUTION', 'HELD_RECORD_ATTACHED')),
    field              text NOT NULL DEFAULT '',       -- hw_serial, model, brand, ...
    hub_value          text NOT NULL DEFAULT '',
    itms_value         text NOT NULL DEFAULT '',
    integration_code   text NOT NULL DEFAULT '',
    resolution         text NOT NULL DEFAULT '',       -- HUB_CORRECT, ITMS_CORRECT, BOTH_VALID, UNDER_INVESTIGATION, ...
    note               text NOT NULL DEFAULT '',
    reference          text NOT NULL DEFAULT '',       -- for a held record: its event id
    recorded_by        text NOT NULL,
    recorded_by_name   text NOT NULL DEFAULT '',
    recorded_at        timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_correction_events_laptop ON correction_events (laptop_id, recorded_at DESC);
CREATE TRIGGER correction_events_append_only BEFORE UPDATE OR DELETE ON correction_events FOR EACH ROW EXECUTE FUNCTION traceability_append_only();

-- Every exchange about traceability: uploads of test records, backfill steps, questions to ITMS, references sent.
CREATE TABLE traceability_sync_log (
    log_id             bigserial PRIMARY KEY,
    at                 timestamptz NOT NULL DEFAULT now(),
    kind               text NOT NULL CHECK (kind IN ('TEST_EVENTS', 'BACKFILL', 'ITMS_FETCH', 'ITMS_REFERENCE')),
    trigger            text NOT NULL DEFAULT '',       -- USB, MANUAL, SCHEDULED
    integration_code   text NOT NULL DEFAULT '',
    laptop_id          uuid,
    registration_id    text NOT NULL DEFAULT '',
    actor              text NOT NULL DEFAULT '',
    ok                 boolean NOT NULL,
    error_category     text NOT NULL DEFAULT '',
    http_status        integer,
    sha256             text NOT NULL DEFAULT '',       -- of an ITMS answer, also when it was the same as the stored one
    detail             text NOT NULL DEFAULT ''        -- counts and reasons in words; never a key or an address
);
CREATE INDEX ix_traceability_sync_log_at ON traceability_sync_log (at DESC);
CREATE INDEX ix_traceability_sync_log_laptop ON traceability_sync_log (laptop_id, at DESC) WHERE laptop_id IS NOT NULL;

-- References an administrator sent to ITMS (a pointer to a Hub record, shown beside the laptop in ITMS).
CREATE TABLE hub_references_sent (
    reference_id       uuid PRIMARY KEY,               -- made once by the Hub; sending it again is safe
    laptop_id          uuid NOT NULL REFERENCES laptops (laptop_id),
    integration_code   text NOT NULL,
    environment        text NOT NULL DEFAULT '',
    device_id          uuid NOT NULL,
    stock_id           text NOT NULL DEFAULT '',
    kind               text NOT NULL CHECK (kind IN ('inspection_history', 'investigation', 'issue', 'final_testing', 'qc', 'note')),
    title              text NOT NULL,
    note               text NOT NULL DEFAULT '',
    url                text NOT NULL DEFAULT '',
    hub_record         text NOT NULL DEFAULT '',
    content_sha256     text NOT NULL,                  -- of destination, kind, title, note, url: the same reference is never made twice
    state              text NOT NULL DEFAULT 'PENDING' CHECK (state IN ('PENDING', 'SENT', 'FAILED')),
    attempts           integer NOT NULL DEFAULT 0,
    created_by         text NOT NULL,
    created_by_name    text NOT NULL DEFAULT '',
    created_at         timestamptz NOT NULL DEFAULT now(),
    sent_at            timestamptz,
    itms_received_at   timestamptz,
    already_recorded   boolean,
    last_error         text NOT NULL DEFAULT '',
    UNIQUE (laptop_id, integration_code, device_id, content_sha256)
);
CREATE INDEX ix_hub_references_sent_laptop ON hub_references_sent (laptop_id, created_at DESC);

-- The scheduled refresh of ITMS history: off for every connection until a Super Admin switches it on.
ALTER TABLE integrations
    ADD COLUMN trace_refresh_enabled   boolean NOT NULL DEFAULT false,
    ADD COLUMN trace_refresh_minutes   integer NOT NULL DEFAULT 360 CHECK (trace_refresh_minutes BETWEEN 30 AND 10080),
    ADD COLUMN trace_refresh_last_at   timestamptz,
    ADD COLUMN trace_refresh_failures  integer NOT NULL DEFAULT 0,
    ADD COLUMN trace_refresh_not_before timestamptz;
