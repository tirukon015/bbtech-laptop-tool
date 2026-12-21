-- 032 (2.15.0): one physical USB, one active registration; and the record of bulk actions on USBs.
--
-- Until now nothing stopped a second registration for a USB that already had one:
--   * "Activate a USB" accepted a name that another USB in use already had, and
--   * a stick that was enrolled under a second registration id simply worked under both records.
-- From 2.15.0 the database itself refuses both. Two things identify a USB:
--   1. Its name, as administrators type it when they activate it (compared without regard to case and spacing).
--   2. The stick itself: the hardware serial number it reports with every heartbeat (usb_devices.hardware_identity).
--      hardware_fingerprint is that serial in one spelling; empty when the stick reports none, or one too short or
--      too uniform to tell sticks apart (for example 00000000).
-- Each may belong to only one USB that is not retired. Retired USBs keep their name and fingerprint as history and do
-- not block a new registration.
--
-- Existing duplicates are not deleted, renamed, suspended or merged. The oldest USB of each group keeps the name or
-- fingerprint; every later one is marked (name_exempt / fingerprint_exempt, duplicate_of, duplicate_note) and gets a
-- line in its history (usb_events, DUPLICATE_FLAGGED), so a Super Admin can see and settle them in USB Management.
-- A marked USB keeps working exactly as before.
--
-- Additive: new columns, two functions, two indexes, one table. No row is removed and no existing value is changed.
-- 2.14.0 runs on the migrated database, except that it can no longer create a second USB with a name in use.
-- Undo: deploy/inspection-hub/rollback/032_usb_duplicate_protection.down.sql

CREATE OR REPLACE FUNCTION bbtech_usb_name_key(label text) RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT lower(btrim(regexp_replace(coalesce(label, ''), '\s+', ' ', 'g')))
$$;

CREATE OR REPLACE FUNCTION bbtech_usb_fingerprint(identity jsonb) RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT CASE WHEN length(s) >= 8 AND (SELECT count(DISTINCT ch) FROM regexp_split_to_table(s, '') AS ch) >= 4 THEN s ELSE '' END
    FROM (SELECT upper(regexp_replace(coalesce(identity ->> 'hardware_serial', ''), '[^A-Za-z0-9]', '', 'g')) AS s) x
$$;

ALTER TABLE usb_devices
    ADD COLUMN IF NOT EXISTS hardware_fingerprint text NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS name_exempt boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS fingerprint_exempt boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS duplicate_of text REFERENCES usb_devices (registration_id),
    ADD COLUMN IF NOT EXISTS duplicate_note text NOT NULL DEFAULT '';

UPDATE usb_devices SET hardware_fingerprint = bbtech_usb_fingerprint(hardware_identity) WHERE hardware_identity IS NOT NULL;

-- Existing USBs in use that share a name: the oldest keeps it, the later ones are marked.
WITH d AS (
    SELECT registration_id, first_value(registration_id) OVER w AS keeper, row_number() OVER w AS n
    FROM usb_devices WHERE status <> 'RETIRED' AND bbtech_usb_name_key(label) <> ''
    WINDOW w AS (PARTITION BY bbtech_usb_name_key(label) ORDER BY number))
UPDATE usb_devices u SET name_exempt = true, duplicate_of = d.keeper,
       duplicate_note = 'Migration 032: had the same name as ' || d.keeper || ' before names had to be unique. Rename one of them.'
FROM d WHERE d.registration_id = u.registration_id AND d.n > 1;

-- Existing USBs in use that report the same stick: the oldest keeps the fingerprint, the later ones are marked.
WITH d AS (
    SELECT registration_id, first_value(registration_id) OVER w AS keeper, row_number() OVER w AS n
    FROM usb_devices WHERE status <> 'RETIRED' AND hardware_fingerprint <> ''
    WINDOW w AS (PARTITION BY hardware_fingerprint ORDER BY number))
UPDATE usb_devices u SET fingerprint_exempt = true, duplicate_of = d.keeper,
       duplicate_note = btrim(u.duplicate_note || ' Migration 032: reports the same hardware serial number as ' || d.keeper || '. Check whether both records are the same stick.')
FROM d WHERE d.registration_id = u.registration_id AND d.n > 1;

INSERT INTO usb_events (registration_id, generation, type, actor, detail)
SELECT registration_id, generation, 'DUPLICATE_FLAGGED', 'migration 032', duplicate_note
FROM usb_devices WHERE name_exempt OR fingerprint_exempt;

CREATE UNIQUE INDEX IF NOT EXISTS ux_usb_devices_name ON usb_devices (bbtech_usb_name_key(label))
    WHERE status <> 'RETIRED' AND NOT name_exempt AND bbtech_usb_name_key(label) <> '';
CREATE UNIQUE INDEX IF NOT EXISTS ux_usb_devices_fingerprint ON usb_devices (hardware_fingerprint)
    WHERE status <> 'RETIRED' AND NOT fingerprint_exempt AND hardware_fingerprint <> '';

-- One row per bulk action a Super Admin ran in USB Management: what was asked, and the result for every USB.
-- Each USB's own change is also in its history (usb_events) and in the audit log, as for a single action.
CREATE TABLE IF NOT EXISTS usb_bulk_runs (
    run_id      bigserial PRIMARY KEY,
    action      text NOT NULL,
    actor_id    text NOT NULL,
    actor_name  text NOT NULL DEFAULT '',
    started_at  timestamptz NOT NULL DEFAULT now(),
    finished_at timestamptz,
    selection   text NOT NULL DEFAULT '',
    reason      text NOT NULL DEFAULT '',
    target      text NOT NULL DEFAULT '',
    total       integer NOT NULL DEFAULT 0,
    succeeded   integer NOT NULL DEFAULT 0,
    failed      integer NOT NULL DEFAULT 0,
    results     jsonb NOT NULL DEFAULT '[]'
);
