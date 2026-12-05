-- One-time codes that put a USB credential onto a stick from the desktop app, without the app ever
-- holding administrator access. Only the SHA-256 of a code is stored. Additive.
CREATE TABLE usb_enrollments (
    code_hash       text PRIMARY KEY,
    registration_id text NOT NULL REFERENCES usb_devices (registration_id),
    created_by      text NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    expires_at      timestamptz NOT NULL,
    used_at         timestamptz,
    used_from       text
);
CREATE INDEX ix_usb_enrollments_registration ON usb_enrollments (registration_id);

-- Failed redemption attempts, for rate limiting per client address.
CREATE TABLE usb_enrollment_failures (
    id          bigserial PRIMARY KEY,
    client      text NOT NULL,
    at          timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_usb_enrollment_failures_client ON usb_enrollment_failures (client, at);
