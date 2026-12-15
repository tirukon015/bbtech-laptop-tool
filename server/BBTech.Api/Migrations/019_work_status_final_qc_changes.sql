-- 019: one status per laptop from real records, QC approvers, Final QC before sale, and hardware
-- changes that need a second person's approval.
--
-- Additive only: two new columns with defaults, three new tables, one setting, one view. No existing
-- row is changed and no existing column, table or constraint is altered.
--
-- To undo (in this order):
--   DROP VIEW laptop_work_status;
--   DROP TABLE material_change_approvals; DROP TABLE material_changes; DROP TABLE final_qc_checks;
--   DELETE FROM platform_settings WHERE key = 'change.required_approvals';
--   ALTER TABLE inspections DROP COLUMN qc_authorized;
--   ALTER TABLE users DROP COLUMN qc_approver;

-- Who may record a Departmental QC PASS. While nobody is marked, the employees registered in a
-- department whose work is QC are the approvers.
ALTER TABLE users ADD COLUMN qc_approver boolean NOT NULL DEFAULT false;

-- Fixed when a Departmental QC decision is received: was the named employee an approver at that time?
-- NULL = not a QC decision, or received before 2.4.0 (never judged afterwards).
ALTER TABLE inspections ADD COLUMN qc_authorized boolean;

-- ============================================================ Final QC (E-commerce, before sale)
-- Separate from Departmental QC and done by a different employee. Rows are never updated: a failed
-- check is followed by rework and a new row.
CREATE TABLE final_qc_checks (
    final_qc_id      uuid PRIMARY KEY,
    laptop_id        uuid NOT NULL REFERENCES laptops (laptop_id),
    outcome          text NOT NULL CHECK (outcome IN ('PASS', 'FAIL')),
    checklist        jsonb NOT NULL,                    -- [{ "id", "label", "result": PASS|FAIL|NA, "note" }]
    notes            text NOT NULL DEFAULT '',
    order_reference  text NOT NULL DEFAULT '',
    employee_ref     text NOT NULL,                     -- who did the check (chosen, not verified)
    employee_name    text NOT NULL,
    qc_inspection_id uuid,                              -- the Departmental QC PASS this check follows
    qc_employee_ref  text NOT NULL DEFAULT '',
    qc_employee_name text NOT NULL DEFAULT '',
    recorded_by      text NOT NULL,                     -- the signed-in Hub account that entered it
    recorded_by_name text NOT NULL DEFAULT '',
    performed_at     timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_final_qc_laptop ON final_qc_checks (laptop_id, performed_at DESC);

-- ============================================================ material hardware changes
CREATE TABLE material_changes (
    change_id          uuid PRIMARY KEY,
    laptop_id          uuid NOT NULL REFERENCES laptops (laptop_id),
    component          text NOT NULL,
    description        text NOT NULL,
    reason             text NOT NULL,
    old_part           text NOT NULL DEFAULT '',
    new_part           text NOT NULL DEFAULT '',
    detected_change_id bigint REFERENCES hardware_changes (change_id),
    performed_by_ref   text NOT NULL DEFAULT '',        -- the employee who changed the part (chosen, not verified)
    performed_by_name  text NOT NULL DEFAULT '',
    recorded_by        text NOT NULL,                   -- the signed-in Hub account; may never approve this change
    recorded_by_name   text NOT NULL DEFAULT '',
    recorded_at        timestamptz NOT NULL DEFAULT now(),
    required_approvals integer NOT NULL DEFAULT 1 CHECK (required_approvals BETWEEN 1 AND 3),
    status             text NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING', 'APPROVED', 'REJECTED')),
    decided_at         timestamptz
);
CREATE INDEX ix_material_changes_laptop ON material_changes (laptop_id, recorded_at DESC);
CREATE INDEX ix_material_changes_open ON material_changes (recorded_at) WHERE status = 'PENDING';

CREATE TABLE material_change_approvals (
    change_id     uuid NOT NULL REFERENCES material_changes (change_id),
    approver      text NOT NULL,
    approver_name text NOT NULL DEFAULT '',
    decision      text NOT NULL CHECK (decision IN ('APPROVE', 'REJECT')),
    note          text NOT NULL DEFAULT '',
    decided_at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (change_id, approver)
);

INSERT INTO platform_settings (key, value) VALUES ('change.required_approvals', '1') ON CONFLICT (key) DO NOTHING;

-- ============================================================ one status per laptop
-- Derived on every read from the records themselves; nothing here is typed in by a person.
-- General Testing never counts. An approval older than a recorded hardware change does not count.
CREATE VIEW laptop_work_status AS
SELECT s.*,
       CASE
           WHEN s.changes_pending > 0 THEN 'CHANGE_AWAITING_APPROVAL'
           WHEN s.final_at IS NOT NULL AND (s.qc_at IS NULL OR s.final_at >= s.qc_at) AND (s.last_change_at IS NULL OR s.last_change_at < s.final_at)
               THEN CASE s.final_outcome WHEN 'PASS' THEN 'READY_FOR_SALE' ELSE 'FINAL_QC_REWORK' END
           WHEN s.qc_at IS NOT NULL AND s.last_change_at IS NOT NULL AND s.last_change_at >= s.qc_at THEN 'RECHECK_AFTER_CHANGE'
           WHEN s.qc_at IS NOT NULL AND (s.hardware_at IS NULL OR s.qc_at >= s.hardware_at OR s.hardware_outcome = 'PASSED')
               THEN CASE s.qc_outcome WHEN 'PASSED' THEN 'READY_FOR_FINAL_QC' WHEN 'FAILED' THEN 'QC_REWORK' ELSE 'QC_IN_PROGRESS' END
           WHEN s.hardware_at IS NOT NULL
               THEN CASE s.hardware_outcome WHEN 'PASSED' THEN 'READY_FOR_SOFTWARE_AND_QC' WHEN 'FAILED' THEN 'HARDWARE_REWORK' ELSE 'HARDWARE_IN_PROGRESS' END
           ELSE 'RECEIVED'
       END AS status
FROM (
    SELECT l.laptop_id, l.manufacturer, l.model, l.serial_number, l.first_seen_at, l.last_seen_at,
           hw.inspection_id AS hardware_inspection_id, hw.outcome AS hardware_outcome, hw.completed_at AS hardware_at, hw.operator_name AS hardware_by,
           qc.inspection_id AS qc_inspection_id, qc.outcome AS qc_outcome, qc.completed_at AS qc_at, qc.operator_name AS qc_by,
           qc.operator_employee_ref AS qc_by_ref, qc.qc_authorized,
           fq.final_qc_id, fq.outcome AS final_outcome, fq.performed_at AS final_at, fq.employee_name AS final_by,
           (SELECT count(*) FROM material_changes m WHERE m.laptop_id = l.laptop_id AND m.status = 'PENDING') AS changes_pending,
           (SELECT max(m.recorded_at) FROM material_changes m WHERE m.laptop_id = l.laptop_id AND m.status = 'APPROVED') AS last_change_at
    FROM laptops l
    LEFT JOIN LATERAL (SELECT i.inspection_id, i.outcome, i.completed_at, i.operator_name FROM inspections i
                       WHERE i.laptop_id = l.laptop_id AND i.is_latest AND i.mode = 'HARDWARE' AND i.work_category <> 'GENERAL'
                       ORDER BY i.completed_at DESC LIMIT 1) hw ON true
    LEFT JOIN LATERAL (SELECT i.inspection_id, i.outcome, i.completed_at, i.operator_name, i.operator_employee_ref, i.qc_authorized FROM inspections i
                       WHERE i.laptop_id = l.laptop_id AND i.is_latest AND i.mode = 'SOFTWARE_QC' AND i.work_category <> 'GENERAL'
                       ORDER BY i.completed_at DESC LIMIT 1) qc ON true
    LEFT JOIN LATERAL (SELECT f.final_qc_id, f.outcome, f.performed_at, f.employee_name FROM final_qc_checks f
                       WHERE f.laptop_id = l.laptop_id ORDER BY f.performed_at DESC LIMIT 1) fq ON true
) s;
