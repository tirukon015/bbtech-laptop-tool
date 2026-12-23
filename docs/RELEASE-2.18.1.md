# Release 2.18.1: email when a support report is sent

## Inspection Hub

When somebody sends a new Help & Support report, the people who handle reports get an email.

- **Who gets it:** active people who may handle reports (the Super Admin, and administrator roles that were
  given "Make changes") and who have a confirmed email address on their Hub account with sign-in switched on.
  The person who sent the report gets none. At most 25 people.
- **What it says:** subject `HUB-REP-000123: <subject>` (with `[Important]` or `[Blocking]` in front when the
  reporter chose that), who sent it, what it is about, the urgency, the first 600 characters of the description
  and a button that opens the report in the Hub. Images are not attached: they stay in the Hub behind sign-in.
- **How it is sent:** through the Hub's existing email queue (`email_messages`, kind `SUPPORT_REPORT`), the same
  one invitations and password resets use: encrypted body, retries after 1, 5, 15 and 60 minutes, and a line on
  the **Sign-in & email** page ("New support report").
- **Never in the way:** the messages are saved together with the report. The same form sent twice makes one
  report and one set of messages. A problem while queueing gives up the email and keeps the report.
- **Needs SMTP:** when the SMTP settings are not in `hub.env` nothing is queued and nothing else changes. See
  [AUTHENTICATION-SETUP.md](AUTHENTICATION-SETUP.md), section 2.
- **Not sent:** nothing to the reporter, and nothing for comments, answers or status changes.

No database migration. Code: `Support.NotifyHandlersAsync` in `server/BBTech.Api/HubSupport.cs`.

## Laptop Tool

No change to the program. The version number is 2.18.1 so that the tool and the Hub carry the same number.

## Tests

`Support218Tests.A_new_report_is_emailed_to_the_handlers_and_to_nobody_else`: only handlers with a confirmed
address are queued (not the reporter, a person without an address, a role that cannot handle reports, or a
switched-off person); the text names the report and links to it; a repeated submission queues nothing more; a
handler's own report goes to the other handlers; a refused report and a Hub without SMTP queue nothing.

## Not tested

- A real mailbox: the live Hub has no SMTP settings yet, so no message has been delivered by it.
