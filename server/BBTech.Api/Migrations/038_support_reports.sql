-- 2.18.0 (Help & Support): people report a problem, ask for a feature or give feedback from inside the Hub and
-- follow it; the people who may change the Hub answer, assign, prioritise and close the reports.
--
--   support_reports             one row per report. report_number (HUB-REP-000001) comes from an identity
--                               sequence: unique, stable, never reused, easy to read out.
--   support_report_events       the report's timeline, append-only: the submission, status / priority /
--                               assignment changes, the reporter's comments, updates to the reporter and
--                               internal notes. `visibility` keeps internal rows from the reporter (a CHECK
--                               forces it for notes, priority and assignment).
--   support_report_attachments  the uploaded images (PNG, JPEG or WebP, at most 4 MB each, five per report).
--                               The bytes are kept here, so the Hub's database backup covers them; they are
--                               served only through the Hub after the access check, never at a public address.
--
-- Additive only: three new tables, one function and one trigger of their own. No existing table, row, function
-- or trigger is changed. Nothing here is sent to USBs, and no other Hub page reads these tables.
CREATE TABLE support_reports (
    id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    report_seq        bigint GENERATED ALWAYS AS IDENTITY,
    report_number     text GENERATED ALWAYS AS ('HUB-REP-' || lpad(report_seq::text, 6, '0')) STORED,
    owner_user_id     text NOT NULL,                       -- users.user_id of the person who reported it
    reporter_name     text NOT NULL,                       -- name and role as they were when it was reported
    reporter_role     text NOT NULL DEFAULT '',
    type              text NOT NULL,
    subject           text NOT NULL,
    description       text NOT NULL,
    urgency           text NOT NULL DEFAULT 'normal',      -- what the reporter said; `priority` is the handler's decision
    status            text NOT NULL DEFAULT 'new',
    priority          text,
    assigned_user_id  text,
    assigned_name     text NOT NULL DEFAULT '',
    duplicate_of      text,
    context           jsonb NOT NULL DEFAULT '{}'::jsonb,  -- page, browser, operating system, device kind, Hub version; nothing else
    client_request_id uuid,                                -- one per opened form: a form sent twice makes one report
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now(),
    public_updated_at timestamptz NOT NULL DEFAULT now(),  -- the last change the reporter can see
    owner_seen_at     timestamptz NOT NULL DEFAULT now(),  -- when the reporter last opened it: "Updated" on My reports
    resolved_at       timestamptz,
    closed_at         timestamptz,
    CONSTRAINT uq_support_reports_number UNIQUE (report_number),
    CONSTRAINT uq_support_reports_client_request UNIQUE (client_request_id),
    CONSTRAINT ck_support_reports_type CHECK (type IN ('BUG', 'USB', 'ACCOUNT', 'DATA', 'FEATURE_REQUEST', 'FEEDBACK', 'SUGGESTION', 'OTHER')),
    CONSTRAINT ck_support_reports_subject CHECK (char_length(btrim(subject)) BETWEEN 3 AND 120),
    CONSTRAINT ck_support_reports_description CHECK (char_length(btrim(description)) BETWEEN 10 AND 5000),
    CONSTRAINT ck_support_reports_urgency CHECK (urgency IN ('normal', 'important', 'blocking')),
    CONSTRAINT ck_support_reports_status CHECK (status IN ('new', 'acknowledged', 'investigating', 'in_progress', 'resolved', 'closed', 'reopened', 'rejected', 'duplicate')),
    CONSTRAINT ck_support_reports_priority CHECK (priority IS NULL OR priority IN ('low', 'medium', 'high', 'critical')),
    CONSTRAINT ck_support_reports_duplicate CHECK ((status = 'duplicate') = (duplicate_of IS NOT NULL)),
    CONSTRAINT ck_support_reports_context CHECK (jsonb_typeof(context) = 'object' AND octet_length(context::text) <= 2048)
);
CREATE INDEX idx_support_reports_owner ON support_reports (owner_user_id, created_at DESC);
CREATE INDEX idx_support_reports_updated ON support_reports (updated_at DESC);
CREATE INDEX idx_support_reports_status ON support_reports (status);

CREATE TABLE support_report_events (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    seq           bigint GENERATED ALWAYS AS IDENTITY,     -- the order the events were written in
    report_id     uuid NOT NULL REFERENCES support_reports(id) ON DELETE CASCADE,
    at            timestamptz NOT NULL DEFAULT clock_timestamp(),
    actor_user_id text NOT NULL,
    actor_name    text NOT NULL,
    -- submitted · status · priority · assignment · comment (the reporter) · update (a handler, to the reporter) · note (internal) · attachment
    kind          text NOT NULL,
    visibility    text NOT NULL,
    body          text NOT NULL DEFAULT '',
    old_value     text NOT NULL DEFAULT '',
    new_value     text NOT NULL DEFAULT '',
    CONSTRAINT ck_support_events_kind CHECK (kind IN ('submitted', 'status', 'priority', 'assignment', 'comment', 'update', 'note', 'attachment')),
    CONSTRAINT ck_support_events_visibility CHECK (visibility IN ('public', 'internal')),
    CONSTRAINT ck_support_events_internal CHECK (kind NOT IN ('note', 'priority', 'assignment') OR visibility = 'internal'),
    CONSTRAINT ck_support_events_body CHECK (char_length(body) <= 5000)
);
CREATE INDEX idx_support_events_report_seq ON support_report_events (report_id, seq);
CREATE INDEX idx_support_events_actor ON support_report_events (actor_user_id, at DESC);

CREATE TABLE support_report_attachments (
    id               uuid PRIMARY KEY DEFAULT gen_random_uuid(),   -- random: the address of the image
    report_id        uuid NOT NULL REFERENCES support_reports(id) ON DELETE CASCADE,
    mime_type        text NOT NULL,
    file_size        integer NOT NULL,
    sha256           text NOT NULL,
    file_name        text NOT NULL DEFAULT '',
    uploaded_by      text NOT NULL,
    uploaded_by_name text NOT NULL,
    created_at       timestamptz NOT NULL DEFAULT now(),
    content          bytea NOT NULL,
    CONSTRAINT ck_support_attachments_mime CHECK (mime_type IN ('image/jpeg', 'image/png', 'image/webp')),
    CONSTRAINT ck_support_attachments_size CHECK (file_size BETWEEN 1 AND 4194304 AND octet_length(content) = file_size),
    CONSTRAINT ck_support_attachments_sha CHECK (sha256 ~ '^[0-9a-f]{64}$')
);
CREATE INDEX idx_support_attachments_report ON support_report_attachments (report_id);
CREATE INDEX idx_support_attachments_uploader ON support_report_attachments (uploaded_by, created_at DESC);

-- The timeline is history: rows are added, never changed (a report's own delete cascades).
CREATE FUNCTION support_events_append_only() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'support_report_events is append-only: % refused', TG_OP;
END
$$;
CREATE TRIGGER tr_support_events_append_only BEFORE UPDATE ON support_report_events
    FOR EACH ROW EXECUTE FUNCTION support_events_append_only();
