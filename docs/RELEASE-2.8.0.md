# Release 2.8.0: speed, Connections, security, code signing

## Speed (measured, not estimated)

Measured on a copy of the production database grown to realistic volume: 60,004 inspections, 360,024 test results,
12,002 laptops, 206 USBs, 65 people, 150,171 sync log rows, 40,055 audit rows (397 MB). Server time per page,
median of three, signed in. Every page answered 200 before and after.

| Page | Before | After |
|---|---|---|
| Dashboard | 1,243 ms | 25 ms |
| Dashboard, this year | 1,371 ms | 103 ms |
| Laptop status (Workflow) | 3,697 ms | 35 ms |
| Final QC | 3,910 ms | 26 ms |
| Testing analytics, this year | 430 ms | 175 ms |
| Performance, this year | 256 ms | 152 ms |
| Inspection history | 105 ms | 46 ms |
| Storage and recovery | 106 ms | 10 ms |
| **All 31 main pages together** | **11,740 ms** | **1,060 ms** |

What caused it and what changed:

- **Laptop status** was a database view that worked out the status of every laptop on every read, on the Dashboard,
  Laptop status and Final QC. It is now a table with the same name and columns, kept current by the database itself:
  when an inspection, a work event, a Final QC check, a hardware change or a laptop changes, that one laptop is
  recomputed in the same transaction. The rules are unchanged (they stay in a view, `laptop_work_status_live`). Every
  test class checks at its end that the table equals the rules for every laptop, and the volume copy was checked
  after 48,000 changes: 0 differences. Migration `024_laptop_status_table.sql`.
- The inspection list filters and counts on the inspections alone and adds the ITMS state only for the 50 shown.
- Storage and recovery reads the latest sync of each USB through its index instead of the whole sync log.
- Yearly analytics, performance and dashboard summaries are read side by side instead of one after another.
- A page view no longer writes the session row; "last active" is kept to the minute.
- Every response carries `Server-Timing` (server time, database time, number of queries), visible in the browser's
  network panel, and any request over 0.5 s is written to the log with those figures.

Already in place and verified: static files are compressed by Cloudflare (brotli) and cached for a year with
`immutable`; pages are `no-store`. From outside, a page costs about 0.10 to 0.15 s on a warm connection, almost all
of it the trip through Cloudflare's tunnel; the Hub itself answers in under 0.05 s for nearly every page.

External systems never slow down navigation: a connection test runs only when asked for, with its own timeout. While
an 8-second test was running, Dashboard answered in 0.08 s, Connections in 0.006 s and USB devices in 0.02 s.

## Connections (System Settings)

One card per connected system with its environment, a plain status (Not configured, Not tested, Connected,
Authentication failed, Unavailable, Disabled), when it was last tested successfully, and three actions: Test
connection, Enable or Disable, Edit connection. A banner says where laptops are sent right now, in red for production.

Adding one is four steps:

1. Choose: ITMS, Staging server, Production server, Cloud API, Custom service.
2. Name, server URL (with an example) and key. Nothing else is asked; header names, timeouts and test paths have
   working defaults under "Advanced settings". The key is stored encrypted and never shown again.
3. TEST CONNECTION: a real request to the other system. The answer in plain words with what to do next: Connected
   successfully, Incorrect API key, Authentication rejected, Server unavailable, Invalid URL, Timeout, Service
   configuration incomplete. "Connected" is only ever said after a real successful answer.
4. Activate: a separate step, possible only after a successful test. Testing never switches anything on. Changing the
   address or the key makes it "not tested" again.

It uses the same encrypted store as API & Environments, so nothing is entered or kept twice. API & Environments stays
for the advanced settings (which USBs may send, the relay, archived profiles, history).

## Security

Reviewed: authentication, sessions, authorisation, device API, secrets, injection, headers, the server and backups.
Fixed:

| Found | Fix |
|---|---|
| Simultaneous wrong passwords could each be checked before the lockout counted them | The attempt is counted before the check, in one statement. Tested with 40 at once: exactly 5 are checked |
| A session lasted its full 8 hours even if the browser was left unattended | Also ends after 2 hours without use |
| Wi-Fi passwords, keys for other systems, sign-in accounts, update channels and Hub-wide settings could be changed by any administrator | Super Admin only, enforced on the server for every form, and a refused attempt is recorded |
| An administrator could move a USB into a group that sends to a different ITMS, which is a Super Admin's decision | Refused unless Super Admin (moves that do not change where laptops go are still allowed) |
| A USB's key could send a "correction" of another USB's inspection | A correction must come from the USB (or computer) that made the record |
| The HTTPS check believed a forwarded-protocol header from any caller | Believed only from the proxy on the same machine |
| The keyless enrollment route had no rate limit; made-up device keys each got their own limit | 60 per minute per address for enrollment, and an overall limit per address before any key is looked at |
| No two-step sign-in | Optional per account: a code from an authenticator app after the password, eight one-time recovery codes, the key encrypted at rest, each code accepted once, wrong codes limited like wrong passwords. My account › Two-step sign-in. `BBTech.Api reset-two-step <user>` for a lost phone |
| No safe way to take an account out of use | `BBTech.Api retire-account <user> ["reason"]`: ends its sessions, removes its password, marks it inactive, keeps its history. Refuses if no other Super Admin could sign in afterwards |

Checked and sound: passwords (PBKDF2-SHA256, 600,000 rounds), session tokens (256-bit, stored hashed, HttpOnly,
Secure, SameSite=Strict), sign-out and password change end sessions on the server, reset and invitation links
(hashed, single use), Google sign-in (state, nonce, PKCE), CSRF on every form, all device and integration endpoints
require a key, keys stored hashed, credentials encrypted and never shown or logged, SQL parameterised, output
encoded, strict Content-Security-Policy, redirects limited to the Hub.

Server: the Hub and PostgreSQL listen on this machine only; PostgreSQL accepts local connections only, with
scram-sha-256; the Hub's database role is not a superuser; the Hub's settings file is readable by root only; the
service runs as its own user with a read-only system. Backups are written nightly, readable by the service account
only, and the newest was **restored into an empty database**: inspections and USBs matched production checksum for
checksum.

## Code signing

See [CODE-SIGNING.md](CODE-SIGNING.md). The released programs had no digital signature, which is why Windows says
"unrecognized app" and "Unknown publisher". The whole pipeline is now in place and is rehearsed on Windows on every
change. Signing a release needs the organisation's code-signing certificate, which only the company can obtain.
Until then no program is published as signed, and the Hub's stable channel accepts only signed programs.

## Upgrade

Migrations 023 (release signatures), 024 (laptop status table) and 025 (two-step sign-in) are additive: 2.7.0 runs
on the migrated database. Rehearsed on a copy of production first.
