-- 011: centrally managed departments and employees, computer activation, USB identity evidence,
-- admin PIN reset codes, and inspection attribution columns. Additive: nothing is removed.

-- Departments: the administrator's own list. Each opens one workflow in the desktop app.
ALTER TABLE departments ADD COLUMN IF NOT EXISTS active boolean NOT NULL DEFAULT true;
ALTER TABLE departments ADD COLUMN IF NOT EXISTS workflow text NOT NULL DEFAULT 'HARDWARE';
ALTER TABLE departments ADD COLUMN IF NOT EXISTS updated_at timestamptz NOT NULL DEFAULT now();
ALTER TABLE departments ADD COLUMN IF NOT EXISTS updated_by text NOT NULL DEFAULT '';
UPDATE departments SET workflow = CASE code
    WHEN 'Hardware' THEN 'HARDWARE' WHEN 'Software' THEN 'SOFTWARE' WHEN 'QC' THEN 'QC'
    WHEN 'E-Commerce' THEN 'ECOMMERCE' WHEN 'Delivery' THEN 'QC' ELSE workflow END;
-- "Delivery" was a lifecycle stage, not a department employees choose.
UPDATE departments SET active = false WHERE code = 'Delivery';
ALTER TABLE departments ADD CONSTRAINT ck_departments_workflow CHECK (workflow IN ('HARDWARE', 'SOFTWARE', 'QC', 'ECOMMERCE'));

-- Employee changes are audited by the application; this records when the directory last changed.
ALTER TABLE users ADD COLUMN IF NOT EXISTS employee_kind text NOT NULL DEFAULT 'EMPLOYEE';

-- Installations: one row per (USB, computer). The computer id is a hash computed by the app from
-- firmware/Windows identifiers; no personal data. ACTIVE rows may work; PENDING wait for an administrator.
CREATE TABLE installations (
    installation_id   uuid PRIMARY KEY,
    registration_id   text NOT NULL REFERENCES usb_devices (registration_id),
    computer_id       text NOT NULL CHECK (computer_id ~ '^[0-9a-f]{64}$'),
    computer_name     text NOT NULL DEFAULT '',
    computer_model    text NOT NULL DEFAULT '',
    status            text NOT NULL CHECK (status IN ('PENDING', 'ACTIVE', 'REVOKED')),
    activated_by      text NOT NULL DEFAULT '',
    activated_at      timestamptz,
    status_reason     text NOT NULL DEFAULT '',
    first_seen_at     timestamptz NOT NULL DEFAULT now(),
    last_seen_at      timestamptz NOT NULL DEFAULT now(),
    app_version       text NOT NULL DEFAULT '',
    UNIQUE (registration_id, computer_id)
);
CREATE INDEX ix_installations_status ON installations (status, last_seen_at DESC);

-- USB identity evidence as last reported (manufacturer, product, serial, volume serial, instance).
-- Informational: the BBTECH registration id and its credential are the identity; these flag changes.
ALTER TABLE usb_devices ADD COLUMN IF NOT EXISTS hardware_identity jsonb;
ALTER TABLE usb_devices ADD COLUMN IF NOT EXISTS hardware_identity_at timestamptz;
-- The credential generation the evidence was recorded under. A different stick (or the app's folder copied
-- to another stick) reporting under the same generation is held until an administrator accepts it.
ALTER TABLE usb_devices ADD COLUMN IF NOT EXISTS hardware_identity_generation integer;
ALTER TABLE usb_devices ADD COLUMN IF NOT EXISTS identity_hold text NOT NULL DEFAULT '';

-- One-time codes an administrator creates to let a USB's local admin PIN be reset.
CREATE TABLE usb_pin_resets (
    code_hash        text PRIMARY KEY,
    registration_id  text NOT NULL REFERENCES usb_devices (registration_id),
    created_by       text NOT NULL,
    created_at       timestamptz NOT NULL DEFAULT now(),
    expires_at       timestamptz NOT NULL,
    used_at          timestamptz
);

-- Attribution: department = the department the inspection was performed under; operator_* = the
-- employee who performed it (chosen at Finish Inspection); performer_department = that employee's
-- registered department(s); department_override = the employee confirmed cross-department work.
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS performer_department text NOT NULL DEFAULT '';
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS department_override boolean NOT NULL DEFAULT false;

INSERT INTO platform_settings (key, value) VALUES
    ('activation.require_computer_approval', 'true'),
    ('activation.max_computers_per_usb', '0'),
    ('activation.offline_days', '7'),
    ('updates.minimum_version', '')
ON CONFLICT (key) DO NOTHING;
