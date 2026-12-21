-- Undo of 031: removes what ITMS reported about Final Testing and shipment, and the time of its last answer.
-- Submissions, their outcomes and the ITMS stage (030) are not touched.
ALTER TABLE itms_submissions
    DROP COLUMN IF EXISTS itms_final_testing_status,
    DROP COLUMN IF EXISTS itms_final_tested_at,
    DROP COLUMN IF EXISTS itms_shipment_status,
    DROP COLUMN IF EXISTS itms_shipped_at,
    DROP COLUMN IF EXISTS itms_reported_at;
DELETE FROM schema_migrations WHERE name = '031_itms_final_testing_shipment.sql';
