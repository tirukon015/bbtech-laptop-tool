-- Undo of 034: removes the attempt history of ITMS submissions and the record of requested retries.
-- The submissions themselves (itms_submissions: outcome, attempts, destination, ITMS stage) are not touched.
DROP INDEX IF EXISTS ix_itms_submissions_serial;
ALTER TABLE itms_submissions
    DROP COLUMN IF EXISTS retry_requested_at,
    DROP COLUMN IF EXISTS retry_requested_by,
    DROP COLUMN IF EXISTS retry_result;
DROP TABLE IF EXISTS itms_submission_events;
DELETE FROM schema_migrations WHERE name = '034_itms_submission_history.sql';
