# Release 2.17.0: role-based access to the Hub, downloads behind sign-in

## Inspection Hub

The Hub is not a public application. From this version, what a person may do after signing in is decided by
their role, and a Super Admin decides it.

### Roles & access (System Settings, Access; Super Admin only)

One table: every role, and three things a role may be given.

| Access | What it allows |
|---|---|
| Open the Hub | Sign in and look at the Hub's pages. |
| Make changes | Record and change things. Only for administrator roles. The Super Admin's own pages (API connections, sign-in accounts, USB activation, settings, updates) stay with the Super Admin. |
| Download the Laptop Tool | Sign in and download the program. |

- A role with nothing ticked cannot sign in.
- The Super Admin role always has everything and cannot be reduced.
- Ticking Make changes also gives Open the Hub.
- A role that loses everything is signed out at once.
- Every change is written to Activity History (`ROLE_ACCESS_CHANGED`).

The server checks the access for every page and every form, whatever the page shows. A page a person may not open
answers "Page not found"; a change they may not make answers "Not allowed" and is written to Activity History.
A view-only role is told so on every page and is not shown save buttons. A role with only Downloads gets a menu
of two entries: Downloads and My account.

After the update nothing changes for anyone: every administrator role starts with all three, and the other roles
(Technician, QC Inspector, E-Commerce Specialist) start with none, as before.

### Letting a person in (System Settings, Sign-in accounts; Super Admin only)

The page lists everyone whose role has access. For a person who has no sign-in yet, the Super Admin enters the
Google address the person will use and presses **Allow Google sign-in**. The person then signs in with
**Continue with Google**. It works only for that address; Google proves it is theirs. No email server is needed.
Suspend and Allow again work as before. (Invitations by email and `set-dashboard-password` still exist.)

### Downloads (new menu entry)

The BBTech Laptop Tool is downloaded from **Downloads** inside the Hub: the newest version on top, every earlier
version below, the EXE only. A person must be signed in and their role must have Download the Laptop Tool. Each
download is written to Activity History (`TOOL_DOWNLOADED`).

The files are the EXE of each version folder under `/var/www/bbtech-downloads/laptop-tool/` (setting
`Hub:DownloadsDirectory`). The public address `/downloads/` no longer serves files: it leads to the sign-in page.

### Database

Migration `037_hub_role_access.sql`: one new table, `hub_role_access`. Additive; no existing row is changed. It
is only about the Hub website: nothing here is sent to USBs, and what an employee may do in an inspection is
unchanged.

## BBTech Laptop Tool

No change. It is the 2.16.0 program with the new version number, so that the tool and the Hub carry the same
number.

## How it was tested

See the GitHub release notes of v2.17.0 for the results of this release.
