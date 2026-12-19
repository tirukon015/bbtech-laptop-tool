-- 2.8.0 (security): two-step sign-in with an authenticator app (time-based codes, RFC 6238), per account and optional.
-- The shared key is stored encrypted (the same key ring as other credentials); recovery codes are stored as SHA-256 only.
-- Additive: 2.7.0 ignores both tables.
-- Reverse: DROP TABLE dashboard_recovery_codes, dashboard_two_step;

CREATE TABLE dashboard_two_step (
    user_id      text PRIMARY KEY REFERENCES users(user_id),
    secret       text NOT NULL,                       -- encrypted, never shown again once confirmed
    confirmed_at timestamptz,                         -- NULL while being set up: sign-in does not ask for a code yet
    last_step    bigint NOT NULL DEFAULT 0,           -- the time step of the last accepted code: a code works once
    created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE dashboard_recovery_codes (
    user_id   text NOT NULL REFERENCES users(user_id),
    code_hash text NOT NULL,
    used_at   timestamptz,
    PRIMARY KEY (user_id, code_hash)
);
