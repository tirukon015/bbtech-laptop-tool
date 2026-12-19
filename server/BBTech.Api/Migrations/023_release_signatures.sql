-- 2.8.0: what the Hub found when it checked a desktop release's digital signature at publication.
-- Additive: existing releases were published unsigned and keep signed = false. The publisher the Hub expects is
-- the setting 'release.publisher' (empty until the organisation's code-signing certificate exists).
-- Reverse: ALTER TABLE app_releases DROP COLUMN signed, DROP COLUMN publisher, DROP COLUMN signature_time;
--          DELETE FROM platform_settings WHERE key = 'release.publisher';
ALTER TABLE app_releases
    ADD COLUMN signed         boolean NOT NULL DEFAULT false,
    ADD COLUMN publisher      text NOT NULL DEFAULT '',
    ADD COLUMN signature_time timestamptz;
INSERT INTO platform_settings (key, value) VALUES ('release.publisher', '') ON CONFLICT (key) DO NOTHING;
