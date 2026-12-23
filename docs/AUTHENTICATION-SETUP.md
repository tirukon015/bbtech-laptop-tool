# Sign-in and email setup (Inspection Hub)

The Hub works with a user ID and password without any of this. Google sign-in and email switch themselves on when their
settings are complete; no code change or new release is needed. Settings live only in the server's environment file
`/etc/bbtech-inspection-hub/hub.env` (root, mode 0600). Never commit that file or paste its contents anywhere.

Who may sign in does not change: only people who already have an administrator role in the Hub. Signing in with Google
never creates an account or gives a role.

Since 2.15.1 a Google account is connected by itself the first time it is used, when the address Google has verified is
the confirmed email address of an active administrator account in the Hub. No password is needed for that. An address that
is only waiting to be confirmed, an account that is switched off, and an account that already has another Google account
are not connected. A Super Admin gives an account its email address under **Accounts**; the person confirms it from the
email the Hub sends.

## 1. Google sign-in

In the [Google Cloud console](https://console.cloud.google.com/), in the project that BBTech uses:

1. **Google Auth Platform → Branding**: app name `BBTech Inspection Hub`, support email, authorised domain `neksdev.tech`.
2. **Audience**: *Internal* if every administrator has an account in your Google Workspace, otherwise *External* (while it
   is in testing, add each administrator as a test user).
3. **Data access**: only `openid`, `email` and `profile`.
4. **Clients → Create client → Web application**.
   Authorised redirect URI, exactly: `https://inspection.neksdev.tech/dashboard/auth/google/callback`.
   No JavaScript origin is needed.
5. Put the client ID and secret in `hub.env`:

   ```
   GOOGLE_AUTH_ENABLED=true
   GOOGLE_CLIENT_ID=...
   GOOGLE_CLIENT_SECRET=...
   GOOGLE_REDIRECT_URI=https://inspection.neksdev.tech/dashboard/auth/google/callback
   GOOGLE_ALLOWED_DOMAIN=
   ```

   `GOOGLE_ALLOWED_DOMAIN` is optional: a Google Workspace domain, other accounts are then refused. Write no comment behind a
   value in this file; it would become part of the value.

An administrator whose Hub account has the same confirmed email address just presses **Continue with Google**. With another
address, connect it once: sign in with the password, **My account → Connect Google**. A person who was invited by email can
also connect Google from the invitation. Disconnecting Google on **My account** does not stop a later sign-in with the same
address from connecting it again; change or remove the account's email address as well when that is wanted.

## 2. Email (SMTP)

```
SMTP_HOST=smtp.example.com
SMTP_PORT=587
SMTP_SECURE=starttls
SMTP_USERNAME=...
SMTP_PASSWORD=...
SMTP_FROM_EMAIL=inspection@example.com
SMTP_FROM_NAME=BBTech Inspection Hub
SMTP_REPLY_TO=
```

Use `SMTP_SECURE=ssl` with port 465. Use an app password if the provider offers them. `SMTP_REPLY_TO` is optional.

Since 2.18.1 a new Help & Support report is also emailed to the people who handle reports and have a confirmed
address; without these settings no such email is sent.

Set SPF and DKIM for the sender's domain at the mail provider, or messages may land in spam. Email is used for invitations,
password reset, confirming an address and security notices. "Accepted by SMTP server" means the mail server took the
message. The Hub cannot see whether it reached the inbox.

### What the live server is missing

None of the settings above are in `hub.env` yet. Required for Google: `GOOGLE_AUTH_ENABLED`, `GOOGLE_CLIENT_ID`,
`GOOGLE_CLIENT_SECRET`, `GOOGLE_REDIRECT_URI`. Required for email: `SMTP_HOST`, `SMTP_PORT`, `SMTP_SECURE`, `SMTP_USERNAME`,
`SMTP_PASSWORD`, `SMTP_FROM_EMAIL`, `SMTP_FROM_NAME`.

## 3. Switch it on and check

```
sudoedit /etc/bbtech-inspection-hub/hub.env
sudo systemctl restart bbtech-inspection-hub
sudo journalctl -u bbtech-inspection-hub -n 30 --no-pager      # says what is on, never a value
```

Then in the Hub, **Sign-in & email**:

- [ ] Google sign-in says *Configured*, and **Check connection to Google** succeeds.
- [ ] **Send test email** arrives, with the right sender name.
- [ ] **My account**: add and confirm your email address.
- [ ] **My account → Connect Google**, sign out, sign in with *Continue with Google*.
- [ ] *Forgot password?* sends a link that works once.
- [ ] A Google account whose address belongs to no Hub account is refused.

Keep one administrator's password sign-in until all of this works. If `EMAIL_PASSWORD_AUTH_ENABLED=false` is set while
Google is not usable, the Hub keeps password sign-in on so nobody is locked out.

## All settings

| Setting | Default | Meaning |
|---|---|---|
| `GOOGLE_*`, `SMTP_*` | empty | as above |
| `APP_URL` | the Hub's public address | used in email links |
| `EMAIL_PASSWORD_AUTH_ENABLED` | `true` | password sign-in |
| `SESSION_TTL` | 480 | minutes a sign-in lasts |
| `PASSWORD_RESET_TOKEN_TTL` | 30 | minutes |
| `EMAIL_VERIFICATION_TOKEN_TTL` | 1440 | minutes |
| `INVITATION_TOKEN_TTL` | 4320 | minutes |

The .NET names (`Google__ClientId`, `Smtp__Host`, …) also work and win when both are set. There is no session secret to set:
sessions are random values, stored only as hashes.

## Problems

| What you see | Reason |
|---|---|
| Google button is grey | Settings incomplete. **Sign-in & email** names the missing one. |
| `redirect_uri_mismatch` at Google | The address in the Google client differs, even by one character. |
| "This Google account has no access to the Hub" | No administrator account has this address as its confirmed email. A Super Admin adds it under **Accounts**, or connect Google in **My account**. |
| Test email fails with an authentication error | Wrong user name, or the provider wants an app password. |
| Email stays *Queued* | The Hub tries again after 1, 5, 15 and 60 minutes, then shows *Failed* with the reason. |
| Nobody can sign in | On the server: `BBTech.Api set-dashboard-password <user id>` with the Hub's environment. |

## Good to know

- Reset, confirmation and invitation links carry their token behind a `#`. A browser never sends that part, so it reaches no server,
  proxy or log. The page passes it on in a form, the Hub keeps it in an encrypted cookie for 15 minutes and goes on at a clean address.
  Without JavaScript the page asks to paste the link. Links from emails sent before 2.3.1 no longer open; ask for a new one.
- The Hub's nginx site has its own log format without queries (`deploy/inspection-hub/inspection.neksdev.tech.conf`).
  `deploy/inspection-hub/test-logging.sh` proves it with a private nginx and also runs in CI.
- Real Google sign-in and real email delivery can only be verified with the real credentials. The automated tests use a
  stand-in for both.
