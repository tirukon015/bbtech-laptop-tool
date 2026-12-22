-- 2.17.0 (role-based access to the Hub website): what each role may do after signing in.
--
-- Until now only administrator roles could sign in, and they could do everything except the Super Admin's own
-- pages. From this version access is given per role by a Super Admin:
--   VIEW       open the Hub's pages
--   MANAGE     make changes (administrator roles only; the Super Admin's own pages stay with the Super Admin)
--   DOWNLOADS  download the BBTech Laptop Tool
-- A role with none of them cannot sign in. The Super Admin role always has everything and has no rows here.
-- This table is only about the Hub website. It is not sent to USBs and changes nothing an inspection may do
-- (permissions, role_permissions and user_permissions stay as they are).
--
-- Additive only. Every administrator role starts with all three, so nobody loses anything by this migration.
CREATE TABLE hub_role_access (
    role_code   text NOT NULL REFERENCES roles(code) ON UPDATE CASCADE ON DELETE CASCADE,
    access_code text NOT NULL CHECK (access_code IN ('VIEW', 'MANAGE', 'DOWNLOADS')),
    granted_by  text,
    granted_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (role_code, access_code)
);

INSERT INTO hub_role_access (role_code, access_code, granted_by)
SELECT r.code, a.code, 'migration 037'
FROM roles r CROSS JOIN (VALUES ('VIEW'), ('MANAGE'), ('DOWNLOADS')) a(code)
WHERE r.is_admin AND r.code <> 'Super Admin'
ON CONFLICT DO NOTHING;
