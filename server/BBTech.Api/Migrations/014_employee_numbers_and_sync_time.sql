-- 2.2.0: automatic employee IDs and an accurate "last sync" for USBs. Additive only; no existing row is removed and no
-- existing user_id or employee_number changes.
--
-- 1. Employee IDs BBE-0001, BBE-0002, ... are taken from a sequence (atomic, so simultaneous registrations never get the
--    same number). It starts after the highest BBE-number already in use. Uniqueness stays enforced by
--    ux_users_employee_number (migration 012).
-- 2. usb_devices.last_sync_at was only set when an inspection was uploaded, so a USB that synced without new inspections
--    showed "never". From 2.2.0 every successful sync (heartbeat) sets it; here it is filled from the sync log.
--
-- Reverse (if ever needed): DROP SEQUENCE employee_number_seq; (last_sync_at values are only timestamps of real syncs.)

CREATE SEQUENCE IF NOT EXISTS employee_number_seq MINVALUE 1 START 1;

SELECT CASE WHEN m > 0 THEN setval('employee_number_seq', m, true) ELSE setval('employee_number_seq', 1, false) END
FROM (SELECT COALESCE(max(substring(employee_number FROM '^BBE-([0-9]{1,9})$')::bigint), 0) AS m
      FROM users WHERE employee_number ~ '^BBE-[0-9]{1,9}$') x;

UPDATE usb_devices d SET last_sync_at = s.last_at
FROM (SELECT registration_id, max(at) AS last_at FROM usb_sync_log GROUP BY registration_id) s
WHERE s.registration_id = d.registration_id AND (d.last_sync_at IS NULL OR d.last_sync_at < s.last_at);
