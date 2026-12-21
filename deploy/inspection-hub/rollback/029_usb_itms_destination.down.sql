-- Undo of migration 029 (2.12.0: one ITMS website per USB), for a rollback to 2.11.0 or 2.10.0.
-- Those versions run on the migrated database as it is and send every USB to the same connection as before, so this
-- is needed only to return the data itself to 028. Take a backup first. Run it as one transaction:
--   psql -v ON_ERROR_STOP=1 --single-transaction -f 029_usb_itms_destination.down.sql
--
-- A USB whose ITMS website was changed with 2.12.0 keeps that choice: only USBs that still have exactly what the
-- migration wrote are returned to their earlier value. USBs registered after the migration are not touched.

UPDATE usb_devices u SET integration_code = b.integration_code, itms_submit = b.itms_submit
FROM migration_029_usb_itms_before b
WHERE b.registration_id = u.registration_id
  AND NOT EXISTS (SELECT 1 FROM usb_events e WHERE e.registration_id = u.registration_id
                    AND e.type IN ('ITMS_PROFILE_ASSIGNED', 'ITMS_PERMISSION_GRANTED', 'ITMS_PERMISSION_REVOKED')
                    AND e.actor <> 'migration 029'
                    AND e.occurred_at > (SELECT applied_at FROM schema_migrations WHERE name = '029_usb_itms_destination.sql'));

UPDATE platform_settings s SET value = b.value FROM migration_029_settings_before b WHERE b.key = s.key;
DELETE FROM platform_settings WHERE key = 'itms.path' AND NOT EXISTS (SELECT 1 FROM migration_029_settings_before WHERE key = 'itms.path');

UPDATE integrations i SET enabled = b.enabled, report_period = b.report_period FROM migration_029_integrations_before b WHERE b.code = i.code;

DROP INDEX IF EXISTS ix_itms_submissions_request;
DROP TABLE migration_029_usb_itms_before;
DROP TABLE migration_029_settings_before;
DROP TABLE migration_029_integrations_before;
DELETE FROM schema_migrations WHERE name = '029_usb_itms_destination.sql';
