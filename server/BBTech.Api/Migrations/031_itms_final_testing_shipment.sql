-- 031 (2.15.0): Final Testing and shipment of a laptop, as its ITMS website reports them.
--
-- From 2.15.0 the Laptop Tool sends Final Testing and shipment updates straight to ITMS. The Hub does not receive
-- or pass on that update and is not where shipment is recorded. ITMS only adds four optional fields to the stage
-- answer the Hub already asks for (030), and the Hub keeps them here to show them beside the stage:
--   final_testing_status: none, pending_final_testing, pending_final_qc, approved, failed
--   final_tested_at
--   shipment_status: not_shipped, shipped, delivered
--   shipped_at
-- NULL means "not reported by ITMS": an older ITMS that does not send the field, a word the Hub does not know, or
-- ITMS was not asked yet. Nothing is worked out or guessed here.
--
-- itms_reported_at is when the Hub last got a usable answer from ITMS for the request (itms_stage_checked_at is
-- when it last tried, also when the try failed). It is filled once for the rows that already carry an answer.
--
-- Additive: five nullable columns. 2.14.0 and earlier run on the migrated database unchanged.
-- Undo: deploy/inspection-hub/rollback/031_itms_final_testing_shipment.down.sql

ALTER TABLE itms_submissions
    ADD COLUMN IF NOT EXISTS itms_final_testing_status text,
    ADD COLUMN IF NOT EXISTS itms_final_tested_at timestamptz,
    ADD COLUMN IF NOT EXISTS itms_shipment_status text,
    ADD COLUMN IF NOT EXISTS itms_shipped_at timestamptz,
    ADD COLUMN IF NOT EXISTS itms_reported_at timestamptz;

UPDATE itms_submissions SET itms_reported_at = itms_stage_checked_at
WHERE itms_reported_at IS NULL AND itms_stage <> '' AND itms_stage_error = '' AND itms_stage_checked_at IS NOT NULL;
