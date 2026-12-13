-- Hardware history of each laptop: snapshots, the parts in them, changes between them, remote scan requests, customer
-- returns, and keys for other BBTech systems. Additive only. device_snapshots (the older /v1 API) is untouched.
--
-- Who owns what: this Hub owns hardware and inspection facts. ITMS owns stock, sales, customers and warranty; the Hub only
-- keeps the reference numbers ITMS gives it (laptop_references) and no customer data.
--
-- Reverse: DROP TABLE laptop_references, laptop_returns, hardware_changes, hardware_components, hardware_snapshots,
--          hardware_scan_requests, integration_keys;

CREATE TABLE integration_keys (
    key_id        uuid PRIMARY KEY,
    name          text NOT NULL,
    key_hash      text NOT NULL UNIQUE,
    can_write     boolean NOT NULL DEFAULT false,           -- may request scans, open returns and set references
    active        boolean NOT NULL DEFAULT true,
    created_by    text NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    last_used_at  timestamptz
);

CREATE TABLE hardware_scan_requests (
    request_id    uuid PRIMARY KEY,
    laptop_id     uuid NOT NULL REFERENCES laptops (laptop_id),
    status        text NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING', 'ASSIGNED', 'RUNNING', 'COMPLETED', 'FAILED', 'EXPIRED', 'CANCELLED')),
    reason        text NOT NULL DEFAULT '',
    requested_by  text NOT NULL,                            -- shown to the technician
    created_at    timestamptz NOT NULL DEFAULT now(),
    expires_at    timestamptz NOT NULL,
    assigned_to   uuid REFERENCES workstations (workstation_id),
    assigned_at   timestamptz,
    finished_at   timestamptz,
    snapshot_id   uuid,
    error         text NOT NULL DEFAULT ''
);
-- One open request per laptop: asking twice returns the same request.
CREATE UNIQUE INDEX ux_scan_requests_open ON hardware_scan_requests (laptop_id) WHERE status IN ('PENDING', 'ASSIGNED', 'RUNNING');
CREATE INDEX ix_scan_requests_created ON hardware_scan_requests (created_at DESC);

-- Never updated or deleted. inventory_json is the exact text that was sent; sha256 is over that text.
CREATE TABLE hardware_snapshots (
    snapshot_id       uuid PRIMARY KEY,
    laptop_id         uuid NOT NULL REFERENCES laptops (laptop_id),
    schema_version    text NOT NULL,
    stage             text NOT NULL DEFAULT '',
    captured_at       timestamptz NOT NULL,
    received_at       timestamptz NOT NULL DEFAULT now(),
    collector_version text NOT NULL DEFAULT '',
    inspection_id     uuid,                                 -- not a foreign key: the inspection may arrive later
    scan_request_id   uuid REFERENCES hardware_scan_requests (request_id),
    workstation_id    uuid NOT NULL REFERENCES workstations (workstation_id),
    sha256            text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    inventory_json    text NOT NULL
);
CREATE INDEX ix_hardware_snapshots_laptop ON hardware_snapshots (laptop_id, captured_at DESC);
CREATE TRIGGER hardware_snapshots_append_only BEFORE UPDATE OR DELETE ON hardware_snapshots FOR EACH ROW EXECUTE FUNCTION bbtech_forbid_change();

-- The identifiable parts of each snapshot, so one part can be traced across laptops.
CREATE TABLE hardware_components (
    snapshot_id uuid NOT NULL REFERENCES hardware_snapshots (snapshot_id),
    ordinal     integer NOT NULL,
    category    text NOT NULL,
    name        text NOT NULL,
    serial      text NOT NULL DEFAULT '',                   -- empty when the part exposes none; never invented
    PRIMARY KEY (snapshot_id, ordinal)
);
CREATE INDEX ix_hardware_components_serial ON hardware_components (upper(serial)) WHERE serial <> '';

CREATE TABLE hardware_changes (
    change_id            bigserial PRIMARY KEY,
    laptop_id            uuid NOT NULL REFERENCES laptops (laptop_id),
    previous_snapshot_id uuid NOT NULL REFERENCES hardware_snapshots (snapshot_id),
    snapshot_id          uuid NOT NULL REFERENCES hardware_snapshots (snapshot_id),
    component            text NOT NULL,
    kind                 text NOT NULL CHECK (kind IN ('REPLACED', 'ADDED', 'REMOVED', 'DETERIORATED', 'UNAVAILABLE', 'INCONSISTENT', 'FIRMWARE')),
    old_value            text NOT NULL DEFAULT '',
    new_value            text NOT NULL DEFAULT '',
    confidence           text NOT NULL CHECK (confidence IN ('HIGH', 'MEDIUM', 'LOW')),
    note                 text NOT NULL DEFAULT '',
    detected_at          timestamptz NOT NULL DEFAULT now(),
    reviewed_by          text,
    reviewed_at          timestamptz,
    review_note          text NOT NULL DEFAULT ''
);
CREATE INDEX ix_hardware_changes_laptop ON hardware_changes (laptop_id, detected_at DESC);
CREATE INDEX ix_hardware_changes_open ON hardware_changes (detected_at DESC) WHERE reviewed_at IS NULL;

CREATE TABLE laptop_references (
    laptop_id  uuid NOT NULL REFERENCES laptops (laptop_id),
    kind       text NOT NULL CHECK (kind IN ('ASSET', 'SALE', 'WARRANTY')),
    reference  text NOT NULL,
    source     text NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (laptop_id, kind)
);
CREATE INDEX ix_laptop_references ON laptop_references (upper(reference));

CREATE TABLE laptop_returns (
    return_id            uuid PRIMARY KEY,
    laptop_id            uuid NOT NULL REFERENCES laptops (laptop_id),
    reference            text NOT NULL DEFAULT '',          -- the ITMS return or claim number
    reason               text NOT NULL,
    status               text NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN', 'REVIEWED')),
    baseline_snapshot_id uuid REFERENCES hardware_snapshots (snapshot_id),
    return_snapshot_id   uuid REFERENCES hardware_snapshots (snapshot_id),
    inspection_id        uuid,
    findings             text NOT NULL DEFAULT '',
    opened_by            text NOT NULL,
    opened_at            timestamptz NOT NULL DEFAULT now(),
    reviewed_by          text,
    reviewed_at          timestamptz
);
CREATE UNIQUE INDEX ux_laptop_returns_open ON laptop_returns (laptop_id) WHERE status = 'OPEN';
