-- 033 (2.15.0): laptop counts per lifecycle stage, as each ITMS website reports them.
--
-- ITMS is the source of truth for where a laptop is: Hardware Inspection, Software Testing, Initial QC, Inventory,
-- E-commerce, Final Testing, Final QC. The Hub asks each enabled ITMS connection (POST /api/devices/lifecycle) and
-- keeps here only the last answer and when it was given: nothing is counted or guessed in the Hub.
--   last_attempt_at / last_error: the last try and why it did not succeed ('' when it did)
--   last_ok_at / generated_at / stages: the last successful answer, kept when a later try fails
-- Additive: one new table. Undo: deploy/inspection-hub/rollback/033_itms_lifecycle.down.sql
CREATE TABLE IF NOT EXISTS itms_lifecycle (
    integration_code text PRIMARY KEY REFERENCES integrations (code),
    last_attempt_at  timestamptz,
    last_error       text NOT NULL DEFAULT '',
    last_ok_at       timestamptz,
    generated_at     timestamptz,
    stages           jsonb,
    requested_by     text NOT NULL DEFAULT ''
);
