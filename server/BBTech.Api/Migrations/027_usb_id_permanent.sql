-- 027 (2.10.0): a USB's id is permanent.
-- Every USB has had an id since 006 (registration_id is the primary key and matches BBT-USB-NNNN), so no USB lacks one
-- and none is generated here. This guard makes the rule hold in the database itself: the id and its number can never
-- be changed or reused by an UPDATE, whatever the program does. Renaming changes only the label.
-- Additive: 2.9.0 never changes these columns, so it runs on the migrated database unchanged.
-- Reverse: DROP TRIGGER usb_devices_id_permanent ON usb_devices; DROP FUNCTION bbtech_usb_id_permanent();

CREATE OR REPLACE FUNCTION bbtech_usb_id_permanent() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.registration_id IS DISTINCT FROM OLD.registration_id OR NEW.number IS DISTINCT FROM OLD.number THEN
        RAISE EXCEPTION 'The id of USB % is permanent and cannot be changed', OLD.registration_id USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER usb_devices_id_permanent BEFORE UPDATE OF registration_id, number ON usb_devices
    FOR EACH ROW EXECUTE FUNCTION bbtech_usb_id_permanent();
