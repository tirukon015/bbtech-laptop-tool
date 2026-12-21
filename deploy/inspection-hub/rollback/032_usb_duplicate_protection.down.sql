-- Undo of 032: removes the duplicate protection of USB registrations and the record of bulk actions.
-- USB registrations, their names, status, ITMS website, credentials, history (usb_events, also the DUPLICATE_FLAGGED
-- and USB_DUPLICATE_BLOCKED lines) and the audit log are not touched. A USB that is held as a duplicate stays held
-- (identity_hold is older than 032): release it on its page, or with
--   UPDATE usb_devices SET identity_hold = '' WHERE registration_id = '...';
DROP INDEX IF EXISTS ux_usb_devices_name;
DROP INDEX IF EXISTS ux_usb_devices_fingerprint;
ALTER TABLE usb_devices
    DROP COLUMN IF EXISTS hardware_fingerprint,
    DROP COLUMN IF EXISTS name_exempt,
    DROP COLUMN IF EXISTS fingerprint_exempt,
    DROP COLUMN IF EXISTS duplicate_of,
    DROP COLUMN IF EXISTS duplicate_note;
DROP FUNCTION IF EXISTS bbtech_usb_fingerprint(jsonb);
DROP FUNCTION IF EXISTS bbtech_usb_name_key(text);
DROP TABLE IF EXISTS usb_bulk_runs;
DELETE FROM schema_migrations WHERE name = '032_usb_duplicate_protection.sql';
