-- Undo of 035: removes the per-attempt test records, their deletions, the conflicts and the backfill reports.
-- Sealed inspections (inspections, inspection_tests), the legacy test_results and every other table are not touched:
-- the attempt rows the backfill made are copies and can be made again. Test records that USBs uploaded since
-- (origin LIVE, BACKFILL_JOURNAL, BACKFILL_CARRIER) exist only here; the Laptop Tool does not send them twice on
-- its own. Export them first if they must be kept:
--   \copy (SELECT * FROM test_attempts) TO 'test_attempts.csv' CSV HEADER
--   \copy (SELECT * FROM test_attempt_deletions) TO 'test_attempt_deletions.csv' CSV HEADER
--   \copy (SELECT * FROM test_attempt_conflicts) TO 'test_attempt_conflicts.csv' CSV HEADER
-- Run 036's undo first (correction_events and the sync log have no reference to these tables, but 036 uses the
-- function traceability_append_only that is dropped here).
DROP INDEX IF EXISTS ix_laptops_serial_upper;
DROP INDEX IF EXISTS ix_inspections_system_uuid;
DROP INDEX IF EXISTS ix_inspections_board_serial;
DROP TABLE IF EXISTS traceability_backfill_items;
DROP TABLE IF EXISTS traceability_backfill_runs;
DROP TABLE IF EXISTS test_attempt_conflicts;
DROP TABLE IF EXISTS test_attempt_deletions;
DROP TABLE IF EXISTS test_attempts;
DROP FUNCTION IF EXISTS test_attempts_guard();
DROP FUNCTION IF EXISTS traceability_append_only();
DELETE FROM schema_migrations WHERE name = '035_test_attempts.sql';
