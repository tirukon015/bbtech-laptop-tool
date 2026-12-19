-- 2.7.0: USB device groups. A group is a named set of USBs (a bench, a site, a pilot) that can share one ITMS
-- profile. A USB is in at most one group. The profile a USB sends to is: its own, else its group's, else the default.
-- Additive: no existing row changes; every USB starts in no group, so 2.6.0 behaves as before on this schema.
-- Reverse: ALTER TABLE usb_devices DROP COLUMN group_id; DROP TABLE usb_groups;

CREATE TABLE usb_groups (
    group_id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name             text NOT NULL CHECK (length(btrim(name)) BETWEEN 2 AND 60),
    description      text NOT NULL DEFAULT '',
    integration_code text REFERENCES integrations (code),
    created_at       timestamptz NOT NULL DEFAULT now(),
    created_by       text NOT NULL DEFAULT '',
    archived_at      timestamptz
);
-- A name is used once among the groups in use; an archived group frees its name.
CREATE UNIQUE INDEX ux_usb_groups_name ON usb_groups (lower(name)) WHERE archived_at IS NULL;

ALTER TABLE usb_devices ADD COLUMN group_id integer REFERENCES usb_groups (group_id);
CREATE INDEX ix_usb_devices_group ON usb_devices (group_id) WHERE group_id IS NOT NULL;
