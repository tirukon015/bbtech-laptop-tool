-- 034 (2.15.0): the history of each ITMS submission, and the check a Super Admin can ask for.
--
-- itms_submissions keeps one row per USB and request with its latest outcome and a counter of attempts. What
-- happened at each attempt was lost. From 2.15.0 every report of a USB, and every check the Hub makes with the
-- ITMS website on request of a Super Admin ("Retry"), adds a line here.
--   source: USB (the Laptop Tool reported an attempt), HUB (the Hub asked the ITMS website about the request),
--           MIGRATION (the state of the submission when this history started)
-- The Hub never holds a laptop's details, so it cannot send a laptop to ITMS itself. retry_* on the submission
-- records that a Super Admin asked for a retry, by whom, and what the check with ITMS found.
-- Additive: one table, three nullable or defaulted columns. Every existing submission keeps its row unchanged and
-- gets one MIGRATION line. Undo: deploy/inspection-hub/rollback/034_itms_submission_history.down.sql
CREATE TABLE IF NOT EXISTS itms_submission_events (
    event_id        bigserial PRIMARY KEY,
    registration_id text NOT NULL,
    request_id      uuid NOT NULL,
    occurred_at     timestamptz NOT NULL DEFAULT now(),
    source          text NOT NULL CHECK (source IN ('USB', 'HUB', 'MIGRATION')),
    outcome         text NOT NULL DEFAULT '',
    error_category  text NOT NULL DEFAULT '',
    http_status     integer,
    actor           text NOT NULL DEFAULT '',
    detail          text NOT NULL DEFAULT '',
    FOREIGN KEY (registration_id, request_id) REFERENCES itms_submissions (registration_id, request_id)
);
CREATE INDEX IF NOT EXISTS ix_itms_submission_events_request ON itms_submission_events (registration_id, request_id, occurred_at);

ALTER TABLE itms_submissions
    ADD COLUMN IF NOT EXISTS retry_requested_at timestamptz,
    ADD COLUMN IF NOT EXISTS retry_requested_by text NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS retry_result text NOT NULL DEFAULT '';

INSERT INTO itms_submission_events (registration_id, request_id, occurred_at, source, outcome, error_category, http_status, actor, detail)
SELECT s.registration_id, s.request_id, s.last_reported_at, 'MIGRATION', s.outcome, s.error_category, s.http_status, s.registration_id,
       'State when the history started: ' || s.attempts || ' report(s) since ' || to_char(s.first_reported_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') || ' UTC.'
FROM itms_submissions s
WHERE NOT EXISTS (SELECT 1 FROM itms_submission_events e WHERE e.registration_id = s.registration_id AND e.request_id = s.request_id);

CREATE INDEX IF NOT EXISTS ix_itms_submissions_serial ON itms_submissions (upper(serial_number));
