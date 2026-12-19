-- 2.4.0: central API management and the per-USB permission to send to ITMS.
-- Additive only. Older desktop versions ignore the new heartbeat fields and never call the new routes.
-- Reverse: DROP TABLE itms_submissions; DROP TABLE integrations;
--          ALTER TABLE usb_devices DROP COLUMN itms_submit, DROP COLUMN itms_granted_by, DROP COLUMN itms_granted_at,
--              DROP COLUMN itms_revoked_by, DROP COLUMN itms_revoked_at, DROP COLUMN itms_reason;
--          DELETE FROM platform_settings WHERE key = 'itms.permission_hours';

-- 1. Permission to send to ITMS: separate from activation, off for every USB until an administrator grants it.
ALTER TABLE usb_devices
    ADD COLUMN itms_submit     boolean NOT NULL DEFAULT false,
    ADD COLUMN itms_granted_by text,
    ADD COLUMN itms_granted_at timestamptz,
    ADD COLUMN itms_revoked_by text,
    ADD COLUMN itms_revoked_at timestamptz,
    ADD COLUMN itms_reason     text NOT NULL DEFAULT '';

-- 2. Outgoing integrations managed in the Hub. The secret is stored only encrypted (ASP.NET Core Data Protection,
--    "dp1:" + ciphertext; the keys are in Hub:KeyDirectory, outside the database). secret_hint is its last 4 characters.
CREATE TABLE integrations (
    code            text PRIMARY KEY,
    name            text NOT NULL,
    service         text NOT NULL,
    environment     text NOT NULL DEFAULT 'test' CHECK (environment IN ('test', 'staging', 'production')),
    base_url        text NOT NULL DEFAULT '',
    enabled         boolean NOT NULL DEFAULT false,
    secret          text NOT NULL DEFAULT '',
    secret_hint     text NOT NULL DEFAULT '',
    secret_set_at   timestamptz,
    secret_set_by   text,
    last_test_at    timestamptz,
    last_test_ok    boolean,
    last_ok_at      timestamptz,
    last_error_at   timestamptz,
    last_error      text NOT NULL DEFAULT '',
    updated_at      timestamptz NOT NULL DEFAULT now(),
    updated_by      text NOT NULL DEFAULT ''
);
INSERT INTO integrations (code, name, service) VALUES ('itms', 'ITMS laptop intake', 'ITMS');

-- 3. What each USB reported about its own direct sendings to ITMS. The Hub never carries the specifications:
--    it keeps only the outcome. One row per USB and request; a retry updates it.
CREATE TABLE itms_submissions (
    registration_id text NOT NULL REFERENCES usb_devices (registration_id),
    request_id      uuid NOT NULL,
    outcome         text NOT NULL CHECK (outcome IN ('RECEIVED', 'ALREADY_RECEIVED', 'FAILED', 'REJECTED', 'UNAUTHORIZED', 'PENDING')),
    error_category  text NOT NULL DEFAULT '',
    http_status     integer,
    serial_number   text NOT NULL DEFAULT '',
    attempts        integer NOT NULL DEFAULT 1,
    first_reported_at timestamptz NOT NULL DEFAULT now(),
    last_reported_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (registration_id, request_id)
);
CREATE INDEX ix_itms_submissions_last ON itms_submissions (last_reported_at DESC);

-- 4. How long a USB may go on sending without the Hub confirming its permission again.
INSERT INTO platform_settings (key, value) VALUES ('itms.permission_hours', '24') ON CONFLICT (key) DO NOTHING;
