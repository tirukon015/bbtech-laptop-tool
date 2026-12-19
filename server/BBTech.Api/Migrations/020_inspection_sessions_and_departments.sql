-- 020: inspections per laptop and the state of each department (2.4.2).
--
-- Additive only: one new table, and the view laptop_work_status is replaced by one with the same
-- columns plus new ones. No existing row, column, table or constraint is changed or removed.
--
-- A laptop is the master asset; an inspection is one pass through the departments. A USB tells the
-- Hub when a new inspection was started ("Save as new inspection"), when the Software inspection
-- was saved, and when the E-Commerce delivery check was recorded. From then on only the records
-- made after the start of the latest inspection decide the laptop's status; every older record
-- stays stored and listed.
--
-- To undo (in this order):
--   DROP VIEW laptop_work_status;
--   DROP TABLE laptop_work_events;
--   then run the CREATE VIEW laptop_work_status statement of migration 019 again.

CREATE TABLE laptop_work_events (
    event_id            uuid PRIMARY KEY,               -- made on the USB; sending it twice stores it once
    laptop_id           uuid NOT NULL REFERENCES laptops (laptop_id),
    type                text NOT NULL CHECK (type IN ('NEW_INSPECTION', 'SOFTWARE_SAVED', 'DELIVERY_CHECK')),
    session_id          text NOT NULL DEFAULT '',       -- the inspection this belongs to (for NEW_INSPECTION: the new one)
    previous_session_id text NOT NULL DEFAULT '',
    session_number      integer NOT NULL DEFAULT 1,
    occurred_at         timestamptz NOT NULL,           -- when it was recorded on the USB
    result              text NOT NULL DEFAULT '',       -- PASS, FAIL or INCOMPLETE; empty for a new inspection
    employee_ref        text NOT NULL DEFAULT '',
    employee_name       text NOT NULL DEFAULT '',
    department          text NOT NULL DEFAULT '',
    note                text NOT NULL DEFAULT '',
    registration_id     text NOT NULL DEFAULT '',       -- the USB that reported it
    received_at         timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX laptop_work_events_laptop ON laptop_work_events (laptop_id, type, occurred_at DESC);

DROP VIEW laptop_work_status;

CREATE VIEW laptop_work_status AS
SELECT d.*,
       CASE
           WHEN 'FAILED' IN (d.hardware_state, d.software_state, d.qc_state) THEN 'FAILED'
           WHEN d.hardware_state = 'COMPLETED' AND d.software_state = 'COMPLETED' AND d.qc_state = 'COMPLETED' THEN 'COMPLETED'
           WHEN 'PENDING' = ALL (ARRAY[d.hardware_state, d.software_state, d.qc_state, d.ecommerce_state]) THEN 'PENDING'
           ELSE 'IN_PROGRESS'
       END AS overall_state
FROM (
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
       END AS status,
       -- Hardware: completed by its saved inspection.
       CASE WHEN s.hardware_at IS NULL THEN 'PENDING'
            ELSE CASE s.hardware_outcome WHEN 'PASSED' THEN 'COMPLETED' WHEN 'FAILED' THEN 'FAILED' ELSE 'IN_PROGRESS' END
       END AS hardware_state,
       -- Software: completed by its own saved inspection. Without one, a QC PASS confirms it,
       -- because QC PASS is only possible when every required Software test passed.
       CASE WHEN s.software_at IS NOT NULL
                THEN CASE s.software_result WHEN 'PASS' THEN 'COMPLETED' WHEN 'FAIL' THEN 'FAILED' ELSE 'IN_PROGRESS' END
            WHEN s.qc_outcome = 'PASSED' AND s.qc_authorized IS NOT FALSE THEN 'COMPLETED'
            ELSE 'PENDING'
       END AS software_state,
       -- QC: only the decision completes it, and a PASS only when recorded by a QC approver and
       -- not followed by an approved hardware change.
       CASE WHEN s.qc_at IS NULL THEN 'PENDING'
            WHEN s.qc_outcome = 'FAILED' THEN 'FAILED'
            WHEN s.qc_outcome = 'PASSED' AND s.qc_authorized IS NOT FALSE AND (s.last_change_at IS NULL OR s.last_change_at < s.qc_at) THEN 'COMPLETED'
            ELSE 'IN_PROGRESS'
       END AS qc_state,
       -- E-Commerce: the later of the Final QC entered in the Hub and the delivery check recorded on a USB,
       -- counted only after the QC decision.
       CASE WHEN s.qc_at IS NULL OR s.ecommerce_at IS NULL OR s.ecommerce_at < s.qc_at THEN 'PENDING'
            WHEN s.ecommerce_result = 'PASS' THEN 'COMPLETED' ELSE 'FAILED'
       END AS ecommerce_state
FROM (
    SELECT l.laptop_id, l.manufacturer, l.model, l.serial_number, l.first_seen_at, l.last_seen_at,
           hw.inspection_id AS hardware_inspection_id, hw.outcome AS hardware_outcome, hw.completed_at AS hardware_at, hw.operator_name AS hardware_by,
           qc.inspection_id AS qc_inspection_id, qc.outcome AS qc_outcome, qc.completed_at AS qc_at, qc.operator_name AS qc_by,
           qc.operator_employee_ref AS qc_by_ref, qc.qc_authorized,
           fq.final_qc_id, fq.outcome AS final_outcome, fq.performed_at AS final_at, fq.employee_name AS final_by,
           (SELECT count(*) FROM material_changes m WHERE m.laptop_id = l.laptop_id AND m.status = 'PENDING') AS changes_pending,
           (SELECT max(m.recorded_at) FROM material_changes m WHERE m.laptop_id = l.laptop_id AND m.status = 'APPROVED') AS last_change_at,
           COALESCE(ses.session_number, 1) AS inspection_number, COALESCE(ses.session_id, '') AS inspection_session_id,
           ses.occurred_at AS inspection_started_at, COALESCE(ses.employee_name, '') AS inspection_started_by, COALESCE(ses.note, '') AS inspection_reason,
           sw.result AS software_result, sw.occurred_at AS software_at, COALESCE(sw.employee_name, CASE WHEN qc.outcome = 'PASSED' THEN qc.operator_name END) AS software_by,
           dc.result AS delivery_result, dc.occurred_at AS delivery_at, dc.employee_name AS delivery_by,
           CASE WHEN dc.occurred_at IS NOT NULL AND (fq.performed_at IS NULL OR dc.occurred_at > fq.performed_at) THEN dc.result ELSE fq.outcome END AS ecommerce_result,
           CASE WHEN dc.occurred_at IS NOT NULL AND (fq.performed_at IS NULL OR dc.occurred_at > fq.performed_at) THEN dc.occurred_at ELSE fq.performed_at END AS ecommerce_at,
           CASE WHEN dc.occurred_at IS NOT NULL AND (fq.performed_at IS NULL OR dc.occurred_at > fq.performed_at) THEN dc.employee_name ELSE fq.employee_name END AS ecommerce_by
    FROM laptops l
    LEFT JOIN LATERAL (SELECT e.session_id, e.session_number, e.occurred_at, e.employee_name, e.note FROM laptop_work_events e
                       WHERE e.laptop_id = l.laptop_id AND e.type = 'NEW_INSPECTION' ORDER BY e.occurred_at DESC LIMIT 1) ses ON true
    LEFT JOIN LATERAL (SELECT i.inspection_id, i.outcome, i.completed_at, i.operator_name FROM inspections i
                       WHERE i.laptop_id = l.laptop_id AND i.is_latest AND i.mode = 'HARDWARE' AND i.work_category <> 'GENERAL'
                         AND (ses.occurred_at IS NULL OR i.completed_at > ses.occurred_at)
                       ORDER BY i.completed_at DESC LIMIT 1) hw ON true
    LEFT JOIN LATERAL (SELECT i.inspection_id, i.outcome, i.completed_at, i.operator_name, i.operator_employee_ref, i.qc_authorized FROM inspections i
                       WHERE i.laptop_id = l.laptop_id AND i.is_latest AND i.mode = 'SOFTWARE_QC' AND i.work_category <> 'GENERAL'
                         AND (ses.occurred_at IS NULL OR i.completed_at > ses.occurred_at)
                       ORDER BY i.completed_at DESC LIMIT 1) qc ON true
    LEFT JOIN LATERAL (SELECT f.final_qc_id, f.outcome, f.performed_at, f.employee_name FROM final_qc_checks f
                       WHERE f.laptop_id = l.laptop_id AND (ses.occurred_at IS NULL OR f.performed_at > ses.occurred_at)
                       ORDER BY f.performed_at DESC LIMIT 1) fq ON true
    LEFT JOIN LATERAL (SELECT e.result, e.occurred_at, e.employee_name FROM laptop_work_events e
                       WHERE e.laptop_id = l.laptop_id AND e.type = 'SOFTWARE_SAVED' AND (ses.occurred_at IS NULL OR e.occurred_at > ses.occurred_at)
                       ORDER BY e.occurred_at DESC LIMIT 1) sw ON true
    LEFT JOIN LATERAL (SELECT e.result, e.occurred_at, e.employee_name FROM laptop_work_events e
                       WHERE e.laptop_id = l.laptop_id AND e.type = 'DELIVERY_CHECK' AND (ses.occurred_at IS NULL OR e.occurred_at > ses.occurred_at)
                       ORDER BY e.occurred_at DESC LIMIT 1) dc ON true
) s
) d;
