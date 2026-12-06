-- bbtech Inspection Hub operations: sync history, versioned remote configuration with targeting, and
-- application releases with integrity data. Additive.

-- One row per USB connection (heartbeat): what the USB reported about itself at that moment.
CREATE TABLE usb_sync_log (
    id                 bigserial PRIMARY KEY,
    registration_id    text NOT NULL REFERENCES usb_devices (registration_id),
    generation         integer NOT NULL,
    at                 timestamptz NOT NULL DEFAULT now(),
    app_version        text NOT NULL DEFAULT '',
    config_version     bigint,
    local_records      integer,
    pending_records    integer,
    storage_free_bytes bigint,
    storage_total_bytes bigint
);
CREATE INDEX ix_usb_sync_log_usb ON usb_sync_log (registration_id, at DESC);
CREATE INDEX ix_usb_sync_log_at ON usb_sync_log (at DESC);

-- Remote configuration. Each publish is a new immutable version; ALL < DEPARTMENT < USB when merged.
-- A version is never edited, only deactivated, so the configuration an inspection ran under stays known.
CREATE TABLE remote_configs (
    version       bigserial PRIMARY KEY,
    scope         text NOT NULL CHECK (scope IN ('ALL', 'DEPARTMENT', 'USB')),
    target        text NOT NULL DEFAULT '',
    settings_json text NOT NULL,
    sha256        text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    note          text NOT NULL DEFAULT '',
    active        boolean NOT NULL DEFAULT true,
    published_by  text NOT NULL DEFAULT '',
    published_at  timestamptz NOT NULL DEFAULT now(),
    CHECK ((scope = 'ALL' AND target = '') OR (scope <> 'ALL' AND target <> ''))
);
CREATE INDEX ix_remote_configs_scope ON remote_configs (scope, target, version DESC) WHERE active;

-- Desktop application releases. The file is stored by the Hub; its SHA-256 is computed by the Hub at publish time.
CREATE TABLE app_releases (
    version          text PRIMARY KEY CHECK (version ~ '^[0-9]+\.[0-9]+\.[0-9]+$'),
    channel          text NOT NULL DEFAULT 'stable' CHECK (channel ~ '^[a-z]{1,20}$'),
    file_name        text NOT NULL,
    sha256           text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    size_bytes       bigint NOT NULL CHECK (size_bytes > 0),
    notes            text NOT NULL DEFAULT '',
    status           text NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE', 'WITHDRAWN')),
    status_reason    text NOT NULL DEFAULT '',
    published_by     text NOT NULL DEFAULT '',
    published_at     timestamptz NOT NULL DEFAULT now()
);
