-- 030 (2.12.2): where a laptop is in the business process, as its ITMS website reports it.
--
-- The Hub knows that a USB sent a laptop and whether ITMS confirmed receiving it (itms_submissions.outcome).
-- What happens afterwards (initial QC, inventory, E-commerce, Final Inspection, Final QC, delivery) is decided and
-- recorded in ITMS only. From 2.12.2 the Hub asks each ITMS website for the stage of the requests that website
-- received and keeps the answer here, so the Dashboard can show the whole flow without the Hub deciding any of it.
--
-- Only a stage word, the QC channel (FC / SHP) and two times are stored. No inspection content, price or customer
-- passes through the Hub. An empty itms_stage means "not known": ITMS was not asked yet, could not be reached,
-- or is an older ITMS without the status address (itms_stage_error says which).
--
-- Additive: four columns with defaults, one index. 2.12.1 and earlier run on the migrated database unchanged.
-- Undo: deploy/inspection-hub/rollback/030_itms_downstream_status.down.sql

ALTER TABLE itms_submissions
    ADD COLUMN IF NOT EXISTS itms_stage text NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS itms_channel text NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS itms_stage_at timestamptz,
    ADD COLUMN IF NOT EXISTS itms_stage_checked_at timestamptz,
    ADD COLUMN IF NOT EXISTS itms_stage_error text NOT NULL DEFAULT '';

CREATE INDEX IF NOT EXISTS ix_itms_submissions_stage_due ON itms_submissions (integration_code, itms_stage_checked_at NULLS FIRST)
    WHERE outcome IN ('RECEIVED', 'ALREADY_RECEIVED');
