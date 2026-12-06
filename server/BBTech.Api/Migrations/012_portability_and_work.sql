-- Platform 2.0: website-centric administration, USB portability, General Testing and Departmental Work.
-- Additive except two CHECK constraints widened and one policy default changed (see below). No data is removed.

-- Departmental Work: a department may run a checklist the administrator publishes in the Hub.
ALTER TABLE departments DROP CONSTRAINT IF EXISTS ck_departments_workflow;
ALTER TABLE departments ADD CONSTRAINT ck_departments_workflow CHECK (workflow IN ('HARDWARE', 'SOFTWARE', 'QC', 'ECOMMERCE', 'CHECKLIST'));

-- Inspections: checklist mode, work category (GENERAL / DEPARTMENTAL) and the employee's permanent Hub reference.
ALTER TABLE inspections DROP CONSTRAINT IF EXISTS inspections_mode_check;
ALTER TABLE inspections ADD CONSTRAINT inspections_mode_check CHECK (mode IN ('HARDWARE', 'SOFTWARE_QC', 'CHECKLIST'));
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS work_category text NOT NULL DEFAULT '';
ALTER TABLE inspections ADD COLUMN IF NOT EXISTS operator_employee_ref text NOT NULL DEFAULT '';
CREATE INDEX IF NOT EXISTS ix_inspections_employee_ref ON inspections (operator_employee_ref);
CREATE INDEX IF NOT EXISTS ix_inspections_employee_id ON inspections (operator_employee_id);

-- Employees: an editable employee number (what people see), separate from the permanent internal id.
ALTER TABLE users ADD COLUMN IF NOT EXISTS employee_number text;
UPDATE users SET employee_number = user_id WHERE employee_number IS NULL;
ALTER TABLE users ALTER COLUMN employee_number SET NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_users_employee_number ON users (lower(employee_number)) WHERE deleted_at IS NULL;

-- Hub-issued one-time codes for this USB: PIN_RESET (older desktop versions) and TECHNICIAN (2.0: formatting
-- preparation, recovery, update install, local audit log). There is no PIN on 2.0 USBs.
ALTER TABLE usb_pin_resets ADD COLUMN IF NOT EXISTS purpose text NOT NULL DEFAULT 'PIN_RESET'
    CHECK (purpose IN ('PIN_RESET', 'TECHNICIAN'));

-- BBTECH Wi-Fi networks, managed only in the Hub and delivered to USBs (hash-checked).
CREATE TABLE IF NOT EXISTS wifi_networks (
    ssid        text PRIMARY KEY CHECK (length(ssid) BETWEEN 1 AND 32),
    security    text NOT NULL CHECK (security IN ('OPEN', 'WPA2', 'WPA3')),
    password    text NOT NULL DEFAULT '',
    hidden      boolean NOT NULL DEFAULT false,
    active      boolean NOT NULL DEFAULT true,
    updated_at  timestamptz NOT NULL DEFAULT now(),
    updated_by  text NOT NULL DEFAULT ''
);

-- Portability (owner decision 2026-12-06): a registered USB works on any compatible computer; binding USBs to
-- approved computers is an explicit administrator policy. Computers are still registered and can be revoked.
UPDATE platform_settings SET value = 'false', updated_at = now()
 WHERE key = 'activation.require_computer_approval' AND value = 'true';
