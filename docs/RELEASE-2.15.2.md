# Inspection Hub 2.15.2

Hub only. The Laptop Tool is unchanged. No database migration.

## ITMS API Connections are for the Super Admin alone

Before, every administrator could open ITMS API Connections and read the list (without the keys, and without being able
to change anything). Now only a Super Admin sees it:

- the entry is not in the menu of anyone else, and neither are the "API Connections" button on the Overview and
  "Add an API connection" under **New**;
- a link to a connection on another page (a USB's page, Submissions) is plain text for them;
- the pages themselves answer "Page not found" to anyone who is not a Super Admin, whatever address is typed;
- every change was already refused on the server for them, and still is.

**Read access keys** under System Settings is a different page and is unchanged.
