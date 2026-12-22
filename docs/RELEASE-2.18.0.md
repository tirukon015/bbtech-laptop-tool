# Release 2.18.0: Help & Support in the Inspection Hub

## Inspection Hub

People report a problem, ask for a feature or give feedback from inside the Hub instead of by message, and
follow the report until it is solved. The people who may change the Hub answer, prioritise, assign and close
the reports.

### For everyone who can sign in (menu: Help & Support)

- **New report**: what it is about (bug, USB or Laptop Tool problem, sign-in or account problem, data problem,
  feature request, feedback, suggestion, other), a subject, a description, how urgent it is, and up to five
  screenshots or photos (PNG, JPEG or WebP, 4 MB each).
- Every report gets a number (`HUB-REP-000001`) that is never reused.
- **My reports**: the person's own reports with their status; a report with an answer they have not read yet is
  marked **Updated**.
- On a report: what happened so far, a comment, one more image, and **Reopen the report** when a resolved
  problem is still happening (with a reason). A closed, rejected or duplicate report takes no more comments.
- This works for every role that can sign in, also a role that has only Downloads or may only look.

### For the people who may change the Hub (role access "Make changes", and the Super Admin)

- **All reports**: every report, newest change first, 25 per page; find by number, subject or person; filter by
  status, kind, priority and who it is assigned to.
- On a report: **Send to the reporter** (an answer the reporter sees) or **Save as internal note** (only
  handlers see it), and status, priority and assignment. A duplicate needs the number of the original report.
- Statuses: New, Acknowledged, Investigating, In progress, Resolved, Closed, Reopened, Rejected, Duplicate.
  Reopened is reached only from a finished report.

### What the server guarantees

- Decided on the server for every request. A report or image that is not the caller's, for a caller who cannot
  handle reports, answers "Page not found", exactly like a number that does not exist.
- Internal notes, priority and assignment never reach the reporter: a rule of the table forces them to be
  internal, and the reporter's timeline is read without internal rows.
- The timeline is append-only (a database trigger refuses changes).
- Images are recognised by their first bytes, never by name; kept in the Hub database (so the nightly backup
  covers them); served only after the access check, with `nosniff`, a sandboxing content security policy and
  `no-store`. Never at a public address.
- Sent with a report, set by the server: the page the person came from (path only, no query), browser and its
  major version, operating system, device kind, Hub version. Nothing else.
- Per person, per ten minutes: 10 reports, 60 messages, 30 images.
- Activity History records who did what to which report number (`SUPPORT_REPORT_CREATED`,
  `SUPPORT_REPORT_STATUS`, `SUPPORT_REPORT_PRIORITY`, `SUPPORT_REPORT_ASSIGNED`, `SUPPORT_REPORT_MESSAGE`),
  never the text of a report.
- No other Hub page reads the report tables; nothing is polled; nothing is sent to USBs.

### Not in this version

Email or push notifications (the Hub has no email server set up), a count in the menu, editing a sent report.

### Database

Migration `038_support_reports.sql`: three new tables (`support_reports`, `support_report_events`,
`support_report_attachments`), one function and one trigger of their own. Additive; no existing table, row,
function or trigger is changed.

## BBTech Laptop Tool

No change. It is the 2.16.0 program with the new version number, so that the tool and the Hub carry the same
number.
