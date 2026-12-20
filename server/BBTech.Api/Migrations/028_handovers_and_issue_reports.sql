-- 028 (2.11.0): handovers between departments in any direction, and issue reports.
--
-- A USB now also tells the Hub when a laptop was handed from one department to another (forward, or back to any
-- department) and when a tester reported an issue. Both are stored in laptop_work_events, beside the notes it
-- already holds, and listed in the laptop's history. They never change a department's state: the status view
-- reads only NEW_INSPECTION, SOFTWARE_SAVED and DELIVERY_CHECK, exactly as before.
--
-- Additive only: two more allowed values of "type" and five new columns with defaults. No existing row is changed.
-- 2.10.0 runs on the migrated database unchanged (it never sends the new types or reads the new columns).
--
-- Reverse (only while no TRANSFER or ISSUE_REPORT row exists):
--   ALTER TABLE laptop_work_events DROP CONSTRAINT laptop_work_events_type_check;
--   ALTER TABLE laptop_work_events ADD CONSTRAINT laptop_work_events_type_check
--       CHECK (type IN ('NEW_INSPECTION', 'SOFTWARE_SAVED', 'DELIVERY_CHECK'));
--   ALTER TABLE laptop_work_events DROP COLUMN from_department, DROP COLUMN to_department, DROP COLUMN direction,
--       DROP COLUMN to_person, DROP COLUMN section;

ALTER TABLE laptop_work_events DROP CONSTRAINT laptop_work_events_type_check;
ALTER TABLE laptop_work_events ADD CONSTRAINT laptop_work_events_type_check
    CHECK (type IN ('NEW_INSPECTION', 'SOFTWARE_SAVED', 'DELIVERY_CHECK', 'TRANSFER', 'ISSUE_REPORT'));

ALTER TABLE laptop_work_events
    ADD COLUMN from_department text NOT NULL DEFAULT '',   -- TRANSFER: the department that had the laptop
    ADD COLUMN to_department   text NOT NULL DEFAULT '',   -- TRANSFER: the department that receives it
    ADD COLUMN direction       text NOT NULL DEFAULT '',   -- TRANSFER: FORWARD, BACKWARD or TRANSFER
    ADD COLUMN to_person       text NOT NULL DEFAULT '',   -- TRANSFER: the person it was handed to, when named
    ADD COLUMN section         text NOT NULL DEFAULT '';   -- the test or inspection section a transfer or issue is about
