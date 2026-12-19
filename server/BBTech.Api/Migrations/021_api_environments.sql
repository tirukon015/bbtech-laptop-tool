-- 2.5.0: API & Environments. Several independent API profiles (staging, production, cloud, custom), one default per
-- kind, a profile per USB, the environment recorded with every sending, and ONE chosen way of sending to ITMS.
-- Additive: existing rows keep their values; the profile 'itms' becomes the default ITMS profile. 2.4.3 runs on
-- this schema (it reads and writes only the columns it knows and only the environments it knew).
-- Reverse: ALTER TABLE itms_submissions DROP COLUMN integration_code, DROP COLUMN environment;
--          ALTER TABLE usb_devices DROP COLUMN integration_code;
--          DROP INDEX ux_integrations_default;
--          ALTER TABLE integrations DROP COLUMN kind, DROP COLUMN api_version, DROP COLUMN auth_type, DROP COLUMN auth_header,
--              DROP COLUMN auth_user, DROP COLUMN timeout_seconds, DROP COLUMN test_path, DROP COLUMN is_default,
--              DROP COLUMN last_sync_at, DROP COLUMN archived_at;
--          (restore the three-value environment check only after no row uses 'cloud' or 'custom')
--          DELETE FROM platform_settings WHERE key = 'itms.path';

-- 1. What a profile is and how to reach it.
ALTER TABLE integrations DROP CONSTRAINT integrations_environment_check;
ALTER TABLE integrations ADD CONSTRAINT integrations_environment_check
    CHECK (environment IN ('test', 'staging', 'production', 'cloud', 'custom'));
ALTER TABLE integrations
    ADD COLUMN kind            text NOT NULL DEFAULT 'ITMS' CHECK (kind IN ('ITMS', 'HUB', 'CLOUD', 'OTHER')),
    ADD COLUMN api_version     text NOT NULL DEFAULT '',
    ADD COLUMN auth_type       text NOT NULL DEFAULT 'API_KEY' CHECK (auth_type IN ('API_KEY', 'BEARER', 'BASIC', 'NONE')),
    ADD COLUMN auth_header     text NOT NULL DEFAULT 'x-itms-api-key',
    ADD COLUMN auth_user       text NOT NULL DEFAULT '',
    ADD COLUMN timeout_seconds integer NOT NULL DEFAULT 15 CHECK (timeout_seconds BETWEEN 3 AND 120),
    ADD COLUMN test_path       text NOT NULL DEFAULT '',
    ADD COLUMN is_default      boolean NOT NULL DEFAULT false,
    ADD COLUMN last_sync_at    timestamptz,
    ADD COLUMN archived_at     timestamptz;
UPDATE integrations SET is_default = true WHERE code = 'itms';
-- One default per kind.
CREATE UNIQUE INDEX ux_integrations_default ON integrations (kind) WHERE is_default AND archived_at IS NULL;

-- 2. The profile a USB sends to. NULL means the default ITMS profile.
ALTER TABLE usb_devices ADD COLUMN integration_code text REFERENCES integrations (code);

-- 3. Which profile and environment received each sending (as the USB reported it).
ALTER TABLE itms_submissions
    ADD COLUMN integration_code text NOT NULL DEFAULT '',
    ADD COLUMN environment      text NOT NULL DEFAULT '';

-- 4. One way of sending to ITMS. DIRECT: the laptop sends, under the Hub's permission (2.4). RELAY: the Hub
--    forwards sealed inspections (1.7). Never both: the other one refuses to send.
INSERT INTO platform_settings (key, value) VALUES ('itms.path', 'DIRECT') ON CONFLICT (key) DO NOTHING;
