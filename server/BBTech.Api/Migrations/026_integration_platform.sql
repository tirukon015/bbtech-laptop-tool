-- 026 (2.9.0): one integration platform for every outgoing connection.
--  * Connections: a new service type PERFORMANCE (employee performance reporting), a permanent unique id, an endpoint,
--    creation history, a draft state for the guided set-up, an explicit permission for internal addresses, an optional
--    backup connection, and the reporting schedule of a performance connection.
--  * ITMS relay queue (itms_outbox): the connection each item is bound to at its first attempt (never changed after,
--    so one request id never reaches two systems), PROCESSING with a lease, bounded retries (GAVE_UP) and CANCELLED.
--    Existing rows keep their state: nothing is re-labelled.
--  * integration_attempts: every delivery attempt of every queue, with the connection and environment it went to.
--  * performance_deliveries: the employee performance queue, one row per connection, period and revision, with a
--    snapshot of exactly what is sent and an idempotency key.
-- Additive: 2.8.0 runs on the migrated database (it never writes the new states or columns).
-- Reverse: deploy/inspection-hub/rollback/026_integration_platform.down.sql (tested by Migration026Tests).

ALTER TABLE integrations DROP CONSTRAINT IF EXISTS integrations_kind_check;
ALTER TABLE integrations ADD CONSTRAINT integrations_kind_check CHECK (kind IN ('ITMS', 'PERFORMANCE', 'HUB', 'CLOUD', 'OTHER'));

ALTER TABLE integrations
    ADD COLUMN connection_id         uuid NOT NULL DEFAULT gen_random_uuid(),
    ADD COLUMN endpoint_path         text NOT NULL DEFAULT '',
    ADD COLUMN allow_internal        boolean NOT NULL DEFAULT false,
    ADD COLUMN allow_internal_reason text NOT NULL DEFAULT '',
    ADD COLUMN backup_code           text REFERENCES integrations (code),
    ADD COLUMN failover_after        integer NOT NULL DEFAULT 0 CHECK (failover_after BETWEEN 0 AND 10),
    ADD COLUMN report_period         text NOT NULL DEFAULT 'OFF' CHECK (report_period IN ('OFF', 'DAILY', 'WEEKLY', 'MONTHLY')),
    ADD COLUMN report_delay_hours    integer NOT NULL DEFAULT 24 CHECK (report_delay_hours BETWEEN 0 AND 168),
    ADD COLUMN report_names          boolean NOT NULL DEFAULT false,
    ADD COLUMN report_departments    boolean NOT NULL DEFAULT false,
    ADD COLUMN report_from           date,
    ADD COLUMN created_at            timestamptz,
    ADD COLUMN created_by            text NOT NULL DEFAULT '',
    ADD COLUMN saved_at              timestamptz;
UPDATE integrations SET created_at = updated_at, created_by = updated_by, saved_at = updated_at;
ALTER TABLE integrations ALTER COLUMN created_at SET DEFAULT now(), ALTER COLUMN created_at SET NOT NULL;
ALTER TABLE integrations ADD CONSTRAINT integrations_connection_id_key UNIQUE (connection_id);
ALTER TABLE integrations ADD CONSTRAINT integrations_backup_not_self CHECK (backup_code IS NULL OR backup_code <> code);

ALTER TABLE itms_outbox DROP CONSTRAINT IF EXISTS itms_outbox_state_check;
ALTER TABLE itms_outbox ADD CONSTRAINT itms_outbox_state_check CHECK (state IN
    ('PENDING', 'HELD', 'PROCESSING', 'FAILED', 'UNCONFIRMED', 'GAVE_UP', 'CANCELLED', 'SYSTEM_ACCEPTED', 'REVIEWER_APPROVED', 'REVIEWER_REJECTED'));
ALTER TABLE itms_outbox
    ADD COLUMN connection_code text REFERENCES integrations (code),
    ADD COLUMN environment     text NOT NULL DEFAULT '',
    ADD COLUMN used_backup     boolean NOT NULL DEFAULT false,
    ADD COLUMN lease_until     timestamptz,
    ADD COLUMN cancelled_at    timestamptz,
    ADD COLUMN cancelled_by    text,
    ADD COLUMN cancel_reason   text NOT NULL DEFAULT '';
DROP INDEX IF EXISTS ix_itms_outbox_due;
CREATE INDEX ix_itms_outbox_due ON itms_outbox (next_attempt_at) WHERE state IN ('PENDING', 'FAILED', 'UNCONFIRMED', 'PROCESSING');
CREATE INDEX ix_itms_outbox_connection ON itms_outbox (connection_code) WHERE connection_code IS NOT NULL;

CREATE TABLE integration_attempts (
    attempt_id      bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    queue           text NOT NULL CHECK (queue IN ('ITMS', 'PERFORMANCE')),
    item_ref        text NOT NULL,
    connection_code text REFERENCES integrations (code),
    environment     text NOT NULL DEFAULT '',
    used_backup     boolean NOT NULL DEFAULT false,
    started_at      timestamptz NOT NULL DEFAULT now(),
    duration_ms     integer NOT NULL DEFAULT 0,
    http_status     integer,
    result          text NOT NULL,
    detail          text NOT NULL DEFAULT ''
);
CREATE INDEX ix_integration_attempts_connection ON integration_attempts (connection_code, started_at DESC);
CREATE INDEX ix_integration_attempts_item ON integration_attempts (queue, item_ref, started_at);

CREATE TABLE performance_deliveries (
    delivery_id     uuid PRIMARY KEY,
    connection_code text NOT NULL REFERENCES integrations (code),
    period_kind     text NOT NULL CHECK (period_kind IN ('DAILY', 'WEEKLY', 'MONTHLY')),
    period_start    date NOT NULL,
    period_end      date NOT NULL,                     -- exclusive
    time_zone       text NOT NULL,
    revision        integer NOT NULL DEFAULT 1 CHECK (revision >= 1),
    idempotency_key text NOT NULL UNIQUE,
    state           text NOT NULL DEFAULT 'PENDING'
                    CHECK (state IN ('PENDING', 'PROCESSING', 'SUCCEEDED', 'FAILED', 'RETRY_SCHEDULED', 'CANCELLED')),
    attempts        integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    lease_until     timestamptz,
    last_attempt_at timestamptz,
    last_http_status integer,
    last_error      text NOT NULL DEFAULT '',
    sent_to_code    text REFERENCES integrations (code),  -- bound at the first attempt, like the ITMS queue
    used_backup     boolean NOT NULL DEFAULT false,
    payload_json    text NOT NULL,
    payload_sha256  text NOT NULL,
    employees       integer NOT NULL,
    requested_by    text NOT NULL,
    reason          text NOT NULL DEFAULT '',
    created_at      timestamptz NOT NULL DEFAULT now(),
    completed_at    timestamptz,
    cancelled_at    timestamptz,
    cancelled_by    text,
    UNIQUE (connection_code, period_kind, period_start, revision),
    CHECK (period_end > period_start)
);
CREATE INDEX ix_performance_deliveries_due ON performance_deliveries (next_attempt_at) WHERE state IN ('PENDING', 'RETRY_SCHEDULED', 'PROCESSING');
CREATE INDEX ix_performance_deliveries_connection ON performance_deliveries (connection_code, created_at DESC);

INSERT INTO platform_settings (key, value) VALUES ('itms.relay.max_attempts', '12'), ('performance.max_attempts', '10')
ON CONFLICT (key) DO NOTHING;
