-- Hardware and Software/QC are independent modes (owner decision): no handover is required before
-- Software or QC work, and a missing Hardware test does not block QC PASS (a FAILED required one still does).
-- 'require_handover_order' = 'true' restores the old order. 'allow_out_of_order_work' is no longer read.
INSERT INTO system_configurations (key, value) VALUES ('require_handover_order', 'false')
ON CONFLICT (key) DO NOTHING;

-- Screen Colour joins the default Hardware checklist (owner decision D5). Existing definitions are not changed.
INSERT INTO test_definitions (department_code, test_id, label, required, skip_allowed, sort_order)
VALUES ('Hardware', 'ScreenColour', 'Screen Colour', true, false, 17)
ON CONFLICT (department_code, test_id) DO NOTHING;

UPDATE system_configurations SET value = (value::int + 1)::text, updated_at = now() WHERE key = 'config_version';
