-- 029 (2.12.0): one ITMS website per USB, chosen by a Super Admin.
--
-- Until now a USB sent to its own connection, else its group's, else the default one, and needed a separate
-- permission (itms_submit). From 2.12.0 a USB sends only to the connection named in usb_devices.integration_code:
-- having one IS the authorisation, and a USB without one does not send to ITMS. Nothing is resolved through a
-- group or a default any more, so a change somewhere else can never move a USB to another ITMS website.
--
-- This migration writes down, per USB, the connection it resolved to before, so no USB changes where it sends:
--   * authorised (itms_submit) without a connection of its own  -> its group's, else the default connection;
--   * not authorised                                             -> no connection (it did not send before either).
-- The values before the change are kept in migration_029_usb_itms_before for the undo script.
--
-- It also switches off what 2.12.0 no longer offers a screen for, so nothing keeps sending unseen: the Hub relay
-- (the Hub never forwards inspections to ITMS; laptops send directly) and connections that are not ITMS.
--
-- No column or table is dropped. 2.11.0 and 2.10.0 run on the migrated database and resolve every USB to the same
-- connection as before (the USB's own connection always came first). Undo:
--   deploy/inspection-hub/rollback/029_usb_itms_destination.down.sql

CREATE TABLE migration_029_usb_itms_before AS
    SELECT registration_id, integration_code, itms_submit FROM usb_devices;
ALTER TABLE migration_029_usb_itms_before ADD PRIMARY KEY (registration_id);

CREATE TABLE migration_029_settings_before AS
    SELECT key, value FROM platform_settings WHERE key IN ('itms.path', 'itms.relay.enabled');

CREATE TABLE migration_029_integrations_before AS
    SELECT code, enabled, report_period FROM integrations WHERE kind <> 'ITMS';

-- 1. Authorised USBs keep the connection they resolved to.
WITH resolved AS (
    SELECT u.registration_id, u.generation,
           coalesce((SELECT g.integration_code FROM usb_groups g WHERE g.group_id = u.group_id AND g.archived_at IS NULL),
                    (SELECT i.code FROM integrations i WHERE i.kind = 'ITMS' AND i.is_default AND i.archived_at IS NULL LIMIT 1)) AS code
    FROM usb_devices u
    WHERE u.itms_submit AND u.integration_code IS NULL
), changed AS (
    UPDATE usb_devices u SET integration_code = r.code
    FROM resolved r WHERE r.registration_id = u.registration_id AND r.code IS NOT NULL
    RETURNING u.registration_id, u.generation, u.integration_code
)
INSERT INTO usb_events (registration_id, generation, type, actor, detail)
    SELECT registration_id, generation, 'ITMS_PROFILE_ASSIGNED', 'migration 029', integration_code || ' (the connection this USB already used)' FROM changed;

-- An authorised USB for which no connection existed at all could not send; it is now simply not assigned.
UPDATE usb_devices SET itms_submit = false WHERE itms_submit AND integration_code IS NULL;

-- 2. A USB that was not authorised has no ITMS website.
WITH changed AS (
    UPDATE usb_devices SET integration_code = NULL WHERE NOT itms_submit AND integration_code IS NOT NULL
    RETURNING registration_id, generation
)
INSERT INTO usb_events (registration_id, generation, type, actor, detail)
    SELECT registration_id, generation, 'ITMS_PROFILE_ASSIGNED', 'migration 029', 'none (this USB was not authorised to send)' FROM changed;

-- 3. Laptops send directly. The Hub relay stays off.
INSERT INTO platform_settings (key, value) VALUES ('itms.path', 'DIRECT')
    ON CONFLICT (key) DO UPDATE SET value = 'DIRECT';
UPDATE platform_settings SET value = 'false' WHERE key = 'itms.relay.enabled';

-- 4. Connections that are not ITMS have no screen any more: switched off, kept with their history.
UPDATE integrations SET enabled = false, report_period = 'OFF', updated_at = now(), updated_by = 'migration 029'
    WHERE kind <> 'ITMS' AND (enabled OR report_period <> 'OFF');

-- 5. Inspection lists now show what the Laptop Tools reported about their own sendings, looked up by request id.
CREATE INDEX IF NOT EXISTS ix_itms_submissions_request ON itms_submissions (request_id);
