-- Platform v2: registered USBs, sealed inspections, unique laptops, delivery history, ITMS relay queue.
-- Additive only: nothing from migrations 001-005 is changed or removed.

-- ============================================================ registered USBs
-- The registration id is generated here, never taken from the USB hardware. One credential
-- (workstations row) per USB generation; formatting a USB starts a new generation with a new key.
CREATE SEQUENCE usb_registration_seq START 1;

CREATE TABLE usb_devices (
    registration_id     text PRIMARY KEY CHECK (registration_id ~ '^BBT-USB-[0-9]{4,}$'),
    number              integer NOT NULL UNIQUE,
    generation          integer NOT NULL DEFAULT 1 CHECK (generation >= 1),
    label               text NOT NULL DEFAULT '',
    status              text NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE', 'SUSPENDED', 'LOST', 'RETIRED')),
    workstation_id      uuid REFERENCES workstations (workstation_id),
    department          text NOT NULL DEFAULT '',
    assigned_to         text NOT NULL DEFAULT '',
    notes               text NOT NULL DEFAULT '',
    registered_at       timestamptz NOT NULL DEFAULT now(),
    registered_by       text NOT NULL DEFAULT '',
    last_seen_at        timestamptz,
    last_sync_at        timestamptz,
    app_version         text NOT NULL DEFAULT '',
    config_version      bigint,
    storage_total_bytes bigint,
    storage_free_bytes  bigint,
    local_records       integer,
    pending_records     integer
);
CREATE UNIQUE INDEX ux_usb_devices_workstation ON usb_devices (workstation_id) WHERE workstation_id IS NOT NULL;

CREATE TABLE usb_events (
    event_id        bigserial PRIMARY KEY,
    registration_id text NOT NULL REFERENCES usb_devices (registration_id),
    generation      integer NOT NULL,
    type            text NOT NULL,
    occurred_at     timestamptz NOT NULL DEFAULT now(),
    actor           text NOT NULL DEFAULT '',
    detail          text NOT NULL DEFAULT ''
);
CREATE INDEX ix_usb_events_usb ON usb_events (registration_id, occurred_at DESC);

-- ============================================================ unique laptops
-- One row per verified identity key (serial:MAKER:SERIAL, uuid:..., board:...). A laptop whose
-- identity could not be verified never gets a row, so two such laptops can never be merged.
CREATE TABLE laptops (
    laptop_id       uuid PRIMARY KEY,
    identity_key    text NOT NULL UNIQUE,
    identity_method text NOT NULL CHECK (identity_method IN ('SERIAL', 'SYSTEM_UUID', 'BOARD')),
    manufacturer    text NOT NULL DEFAULT '',
    model           text NOT NULL DEFAULT '',
    serial_number   text NOT NULL DEFAULT '',
    first_seen_at   timestamptz NOT NULL,
    last_seen_at    timestamptz NOT NULL
);

-- ============================================================ sealed inspections
-- record_json is the exact canonical text whose SHA-256 is sha256. Rows are never updated except
-- is_latest (set to false when a later revision arrives). The other columns are copies for querying.
CREATE TABLE inspections (
    inspection_id            uuid NOT NULL,
    revision                 integer NOT NULL CHECK (revision >= 1),
    sha256                   text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    receipt_id               text NOT NULL UNIQUE,
    is_latest                boolean NOT NULL DEFAULT true,
    mode                     text NOT NULL CHECK (mode IN ('HARDWARE', 'SOFTWARE_QC')),
    outcome                  text NOT NULL CHECK (outcome IN ('PASSED', 'FAILED', 'INCOMPLETE', 'UNKNOWN')),
    department               text NOT NULL DEFAULT '',
    operator_name            text NOT NULL DEFAULT '',
    operator_employee_id     text NOT NULL DEFAULT '',
    department_mismatch      boolean NOT NULL DEFAULT false,
    usb_registration_id      text REFERENCES usb_devices (registration_id),
    usb_generation           integer,
    workstation_id           uuid REFERENCES workstations (workstation_id),
    laptop_id                uuid REFERENCES laptops (laptop_id),
    identity_method          text NOT NULL,
    manufacturer             text NOT NULL DEFAULT '',
    model                    text NOT NULL DEFAULT '',
    serial_number            text NOT NULL DEFAULT '',
    started_at               timestamptz NOT NULL,
    completed_at             timestamptz NOT NULL,
    -- Reporting day in the business calendar (Asia/Kuala_Lumpur), fixed at ingest.
    local_date               date NOT NULL,
    -- True when the tool's clock differed from the server's by more than a day at upload.
    clock_suspect            boolean NOT NULL DEFAULT false,
    tool_version             text NOT NULL DEFAULT '',
    test_definitions_version integer NOT NULL DEFAULT 1,
    itms_request_id          uuid NOT NULL,
    record_json              text NOT NULL,
    record                   jsonb NOT NULL,
    received_at              timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (inspection_id, revision)
);
CREATE UNIQUE INDEX ux_inspections_latest ON inspections (inspection_id) WHERE is_latest;
CREATE INDEX ix_inspections_date ON inspections (local_date) WHERE is_latest;
CREATE INDEX ix_inspections_laptop ON inspections (laptop_id, completed_at DESC) WHERE is_latest;
CREATE INDEX ix_inspections_usb ON inspections (usb_registration_id, completed_at DESC) WHERE is_latest;
CREATE INDEX ix_inspections_serial ON inspections (upper(serial_number)) WHERE is_latest;

CREATE TABLE inspection_tests (
    inspection_id uuid NOT NULL,
    revision      integer NOT NULL,
    test_id       text NOT NULL,
    name          text NOT NULL DEFAULT '',
    status        text NOT NULL,
    mandatory     boolean NOT NULL DEFAULT false,
    PRIMARY KEY (inspection_id, revision, test_id),
    FOREIGN KEY (inspection_id, revision) REFERENCES inspections (inspection_id, revision)
);
CREATE INDEX ix_inspection_tests_status ON inspection_tests (test_id, status);

-- ============================================================ delivery history
-- Append-only. Every state shown to a person is derived from these rows; none is assumed.
CREATE TABLE inspection_events (
    event_id      bigserial PRIMARY KEY,
    inspection_id uuid NOT NULL,
    revision      integer NOT NULL,
    type          text NOT NULL,
    occurred_at   timestamptz NOT NULL,
    recorded_at   timestamptz NOT NULL DEFAULT now(),
    actor         text NOT NULL DEFAULT '',
    reference     text,
    item_id       text,
    path          text,
    detail        text,
    FOREIGN KEY (inspection_id, revision) REFERENCES inspections (inspection_id, revision)
);
CREATE INDEX ix_inspection_events_inspection ON inspection_events (inspection_id, revision, event_id);
-- A client may report the same local event again after a retry; keep one copy.
CREATE UNIQUE INDEX ux_inspection_events_client ON inspection_events (inspection_id, revision, type, occurred_at, actor)
    WHERE type IN ('SAVED_ON_USB', 'QR_GENERATED', 'JSON_EXPORTED', 'LOCAL_COPY_CLEANED');

-- ============================================================ ITMS relay queue
-- One row per inspection revision that should reach ITMS. state mirrors BBTech.Core.Records.ItmsState,
-- plus PENDING (queued, not attempted) and HELD (relay switched off or not configured).
CREATE TABLE itms_outbox (
    inspection_id   uuid NOT NULL,
    revision        integer NOT NULL,
    request_id      uuid NOT NULL UNIQUE,
    state           text NOT NULL DEFAULT 'PENDING'
                    CHECK (state IN ('PENDING', 'HELD', 'FAILED', 'UNCONFIRMED', 'SYSTEM_ACCEPTED', 'REVIEWER_APPROVED', 'REVIEWER_REJECTED')),
    path            text NOT NULL DEFAULT 'RELAY',
    requested_by    text NOT NULL DEFAULT '',
    attempts        integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    last_attempt_at timestamptz,
    last_error      text,
    request_no      text,
    item_id         text,
    item_status     text,
    created_at      timestamptz NOT NULL DEFAULT now(),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (inspection_id, revision),
    FOREIGN KEY (inspection_id, revision) REFERENCES inspections (inspection_id, revision)
);
CREATE INDEX ix_itms_outbox_due ON itms_outbox (next_attempt_at) WHERE state IN ('PENDING', 'FAILED', 'UNCONFIRMED');

-- ============================================================ versioned test definitions
-- Every published set is kept, so an old inspection can always be read against the set it used.
CREATE TABLE test_definition_sets (
    version      integer PRIMARY KEY,
    sha256       text NOT NULL,
    json         text NOT NULL,
    published_by text NOT NULL DEFAULT '',
    published_at timestamptz NOT NULL DEFAULT now()
);

-- ============================================================ platform settings (non-secret)
CREATE TABLE platform_settings (
    key        text PRIMARY KEY,
    value      text NOT NULL,
    updated_by text NOT NULL DEFAULT '',
    updated_at timestamptz NOT NULL DEFAULT now()
);
INSERT INTO platform_settings (key, value) VALUES
    ('itms.relay.enabled', 'false'),
    ('itms.relay.auto', 'true'),
    ('reporting.timezone', 'Asia/Kuala_Lumpur'),
    ('retention.local.days', '30'),
    ('retention.local.require_itms', 'false');
