-- Hub accounts: email address, Google sign-in, password reset, email verification, invitations and outgoing email.
-- Additive only. No existing row, role, password or session is changed: an administrator who signs in with a user ID and
-- password today keeps doing so, with or without an email address.
--
-- Kept apart on purpose: who a person is (users), how they prove it (dashboard_credentials, auth_identities), whether they may
-- sign in to the Hub (hub_accounts.sign_in_enabled, users.active) and what they may do (users.role_code, user_permissions).
--
-- Reverse: DROP TABLE email_messages, auth_throttle, oauth_states, auth_tokens, auth_identities, hub_accounts;
--          ALTER TABLE dashboard_sessions DROP COLUMN method, DROP COLUMN device;

CREATE TABLE hub_accounts (
    user_id           text PRIMARY KEY REFERENCES users (user_id),
    email             text,                                  -- only ever a VERIFIED address; NULL until one is confirmed
    email_verified_at timestamptz,
    pending_email     text,                                  -- waiting for its confirmation link; gives no rights
    sign_in_enabled   boolean NOT NULL DEFAULT true,
    last_sign_in_at   timestamptz,
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now(),
    CHECK ((email IS NULL) = (email_verified_at IS NULL))
);
CREATE UNIQUE INDEX ux_hub_accounts_email ON hub_accounts (lower(email)) WHERE email IS NOT NULL;

-- A sign-in with an outside provider. The provider's permanent subject identifies the person, never the email address.
CREATE TABLE auth_identities (
    provider     text NOT NULL CHECK (provider IN ('google')),
    subject      text NOT NULL,
    user_id      text NOT NULL REFERENCES users (user_id),
    email        text NOT NULL DEFAULT '',                   -- as the provider reported it when linked; shown only
    linked_at    timestamptz NOT NULL DEFAULT now(),
    last_used_at timestamptz,
    PRIMARY KEY (provider, subject),
    UNIQUE (user_id, provider)
);

-- One-time links sent by email. Only the SHA-256 of a token is stored.
CREATE TABLE auth_tokens (
    token_hash text PRIMARY KEY,
    purpose    text NOT NULL CHECK (purpose IN ('RESET_PASSWORD', 'VERIFY_EMAIL', 'INVITE')),
    user_id    text NOT NULL REFERENCES users (user_id),
    email      text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    used_at    timestamptz
);
CREATE INDEX ix_auth_tokens_user ON auth_tokens (user_id, purpose);

-- A Google sign-in in progress: ten minutes, used once. The state itself is only in the browser; here is its SHA-256.
CREATE TABLE oauth_states (
    state_hash    text PRIMARY KEY,
    purpose       text NOT NULL CHECK (purpose IN ('SIGN_IN', 'LINK', 'INVITE')),
    nonce         text NOT NULL,
    code_verifier text NOT NULL,
    user_id       text REFERENCES users (user_id),           -- LINK and INVITE: the account being linked
    proof_hash    text,                                      -- LINK: the session that asked; INVITE: the invitation
    return_to     text NOT NULL DEFAULT '/dashboard',
    expires_at    timestamptz NOT NULL
);

-- Attempts, for rate limits that survive a restart. Buckets hold hashes, never addresses or names.
CREATE TABLE auth_throttle (
    bucket text NOT NULL,
    at     timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_auth_throttle ON auth_throttle (bucket, at);

-- Outgoing email. ACCEPTED means the mail server took it, never that it reached an inbox.
CREATE TABLE email_messages (
    message_id      uuid PRIMARY KEY,
    kind            text NOT NULL,
    user_id         text REFERENCES users (user_id),
    recipient       text NOT NULL,
    subject         text NOT NULL,
    body_protected  text,                                    -- encrypted (links are secrets); removed once sent or given up
    status          text NOT NULL DEFAULT 'QUEUED' CHECK (status IN ('QUEUED', 'ACCEPTED', 'FAILED')),
    attempts        integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    last_error      text NOT NULL DEFAULT '',                -- a category and plain explanation; never server credentials
    created_at      timestamptz NOT NULL DEFAULT now(),
    finished_at     timestamptz
);
CREATE INDEX ix_email_messages_queue ON email_messages (next_attempt_at) WHERE status = 'QUEUED';
CREATE INDEX ix_email_messages_created ON email_messages (created_at DESC);

ALTER TABLE dashboard_sessions ADD COLUMN method text NOT NULL DEFAULT 'password';
ALTER TABLE dashboard_sessions ADD COLUMN device text NOT NULL DEFAULT '';
