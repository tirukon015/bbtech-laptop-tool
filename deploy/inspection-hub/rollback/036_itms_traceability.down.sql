-- Undo of 036: removes the stored ITMS answers, the links to ITMS laptops, the recorded resolutions, the
-- traceability log, the list of references sent and the settings of the scheduled refresh.
-- ITMS itself is not touched: its data can be fetched again. What exists only here and is lost: the resolutions
-- people recorded (correction_events) and the list of references sent (ITMS keeps the references themselves).
-- Export them first if they must be kept:
--   \copy (SELECT * FROM correction_events) TO 'correction_events.csv' CSV HEADER
--   \copy (SELECT * FROM hub_references_sent) TO 'hub_references_sent.csv' CSV HEADER
ALTER TABLE integrations
    DROP COLUMN IF EXISTS trace_refresh_enabled,
    DROP COLUMN IF EXISTS trace_refresh_minutes,
    DROP COLUMN IF EXISTS trace_refresh_last_at,
    DROP COLUMN IF EXISTS trace_refresh_failures,
    DROP COLUMN IF EXISTS trace_refresh_not_before;
DROP TABLE IF EXISTS hub_references_sent;
DROP TABLE IF EXISTS traceability_sync_log;
DROP TABLE IF EXISTS correction_events;
DROP TABLE IF EXISTS itms_unregistered_requests;
DROP TABLE IF EXISTS itms_snapshot_references;
DROP TABLE IF EXISTS itms_snapshot_stage_changes;
DROP TABLE IF EXISTS itms_snapshot_events;
DROP TABLE IF EXISTS itms_snapshot_round_items;
DROP TABLE IF EXISTS itms_snapshot_rounds;
DROP TABLE IF EXISTS itms_snapshot_reviews;
DROP TABLE IF EXISTS itms_history_snapshots;
DROP TABLE IF EXISTS itms_laptop_links;
DELETE FROM schema_migrations WHERE name = '036_itms_traceability.sql';
