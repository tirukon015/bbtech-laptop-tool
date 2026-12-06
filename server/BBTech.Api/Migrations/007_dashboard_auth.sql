-- Dashboard sign-in for administrators. Passwords are stored as PBKDF2-SHA256 hashes only;
-- session tokens are stored as SHA-256 hashes only. Additive.
CREATE TABLE dashboard_credentials (
    user_id       text PRIMARY KEY REFERENCES users (user_id),
    password_hash text NOT NULL,
    salt          text NOT NULL,
    iterations    integer NOT NULL CHECK (iterations >= 100000),
    failed_count  integer NOT NULL DEFAULT 0,
    locked_until  timestamptz,
    updated_at    timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE dashboard_sessions (
    token_hash   text PRIMARY KEY,
    user_id      text NOT NULL REFERENCES users (user_id),
    created_at   timestamptz NOT NULL DEFAULT now(),
    expires_at   timestamptz NOT NULL,
    last_seen_at timestamptz NOT NULL DEFAULT now(),
    revoked      boolean NOT NULL DEFAULT false
);
CREATE INDEX ix_dashboard_sessions_user ON dashboard_sessions (user_id);
