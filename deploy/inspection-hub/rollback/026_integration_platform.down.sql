-- Undo of migration 026 (2.9.0 integration platform), for a rollback to 2.8.0.
-- 2.8.0 runs on the migrated database as it is, so this is needed only to return the schema itself to 025.
-- It refuses (and changes nothing) while any row uses something 2.8.0 does not know: a PERFORMANCE connection, an
-- ITMS relay item in a new state, or a delivery record. Take a backup first. Run it as one transaction:
--   psql -v ON_ERROR_STOP=1 --single-transaction -f 026_integration_platform.down.sql
-- The attempt history and performance reports are dropped with their tables: export them first if they are needed.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM integrations WHERE kind = 'PERFORMANCE') THEN
        RAISE EXCEPTION 'Archive and remove the employee performance connections first: 2.8.0 does not know them.';
    END IF;
    IF EXISTS (SELECT 1 FROM itms_outbox WHERE state IN ('PROCESSING', 'GAVE_UP', 'CANCELLED')) THEN
        RAISE EXCEPTION 'ITMS relay items are in a 2.9.0 state (PROCESSING, GAVE_UP or CANCELLED): settle them first.';
    END IF;
END $$;

DROP TABLE performance_deliveries;
DROP TABLE integration_attempts;

DROP INDEX ix_itms_outbox_connection;
DROP INDEX ix_itms_outbox_due;
CREATE INDEX ix_itms_outbox_due ON itms_outbox (next_attempt_at) WHERE state IN ('PENDING', 'FAILED', 'UNCONFIRMED');
ALTER TABLE itms_outbox
    DROP COLUMN connection_code, DROP COLUMN environment, DROP COLUMN used_backup, DROP COLUMN lease_until,
    DROP COLUMN cancelled_at, DROP COLUMN cancelled_by, DROP COLUMN cancel_reason;
ALTER TABLE itms_outbox DROP CONSTRAINT itms_outbox_state_check;
ALTER TABLE itms_outbox ADD CONSTRAINT itms_outbox_state_check CHECK (state IN
    ('PENDING', 'HELD', 'FAILED', 'UNCONFIRMED', 'SYSTEM_ACCEPTED', 'REVIEWER_APPROVED', 'REVIEWER_REJECTED'));

ALTER TABLE integrations DROP CONSTRAINT integrations_backup_not_self;
ALTER TABLE integrations DROP CONSTRAINT integrations_connection_id_key;
ALTER TABLE integrations
    DROP COLUMN connection_id, DROP COLUMN endpoint_path, DROP COLUMN allow_internal, DROP COLUMN allow_internal_reason,
    DROP COLUMN backup_code, DROP COLUMN failover_after, DROP COLUMN report_period, DROP COLUMN report_delay_hours,
    DROP COLUMN report_names, DROP COLUMN report_departments, DROP COLUMN report_from, DROP COLUMN created_at,
    DROP COLUMN created_by, DROP COLUMN saved_at;
ALTER TABLE integrations DROP CONSTRAINT integrations_kind_check;
ALTER TABLE integrations ADD CONSTRAINT integrations_kind_check CHECK (kind IN ('ITMS', 'HUB', 'CLOUD', 'OTHER'));

DELETE FROM platform_settings WHERE key IN ('itms.relay.max_attempts', 'performance.max_attempts');
DELETE FROM schema_migrations WHERE name LIKE '026%';
