-- Undo of 030: removes what ITMS reported about downstream stages. Submissions and their outcomes are not touched.
DROP INDEX IF EXISTS ix_itms_submissions_stage_due;
ALTER TABLE itms_submissions
    DROP COLUMN IF EXISTS itms_stage,
    DROP COLUMN IF EXISTS itms_channel,
    DROP COLUMN IF EXISTS itms_stage_at,
    DROP COLUMN IF EXISTS itms_stage_checked_at,
    DROP COLUMN IF EXISTS itms_stage_error;
DELETE FROM schema_migrations WHERE name = '030_itms_downstream_status.sql';
