-- 2.1.1: store, as columns, facts the desktop already seals into every record but which were only inside record_json:
-- the department CODE (stable; the display name can be renamed), the test-definition hash, the mismatch reason and the
-- configuration version. Additive only: new columns with defaults, filled from the sealed records. No data is removed.

ALTER TABLE inspections ADD COLUMN IF NOT EXISTS department_code text NOT NULL DEFAULT '';
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS test_definitions_sha256 text NOT NULL DEFAULT '';
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS mismatch_reason text NOT NULL DEFAULT '';
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS config_version bigint;

UPDATE inspections SET
    department_code         = COALESCE(record -> 'operator' ->> 'department_code', ''),
    test_definitions_sha256 = COALESCE(record -> 'test_definitions' ->> 'sha256', ''),
    mismatch_reason         = COALESCE(record -> 'operator' ->> 'mismatch_reason', ''),
    config_version          = CASE WHEN (record ->> 'config_version') ~ '^[0-9]{1,18}$' THEN (record ->> 'config_version')::bigint END
WHERE department_code = '' AND test_definitions_sha256 = '';

CREATE INDEX IF NOT EXISTS ix_inspections_department_code ON inspections (department_code);
