# BBTech Inspection Hub 2.6.0

A new interface for the Inspection Hub. What it looks like, which reference patterns it follows, its colours and
components: [HUB-UI-2.6.md](HUB-UI-2.6.md).

## What changed

| Part | Change |
|---|---|
| Hub shell | Navy sidebar in four groups, top bar with search, USB sync state, theme and "New" |
| Hub pages | Every page on one design system: cards, tables, pills, tabs, forms |
| Dashboard | Five figures with the trend, Needs attention, Recent inspections, Workflow & QC, Quick access |
| System Settings | A list of its pages beside the page; API profiles as cards |
| Sign-in | Same blue and font |
| Laptop Tool | Not changed. 2.5.0 stays the current desktop version |
| Database | No migration |

## What did not change

Every page address, every form, the `/v2` API, the QC rules, the USB lifecycle, API & Environments, the reporting
time zone and all stored data. Hub 2.6.0 can be replaced by 2.5.0 at any time without touching the database.

## Setup still open

Nothing new. ITMS and cloud addresses and credentials are entered under **System Settings › API & Environments**
([API-ENVIRONMENTS.md](API-ENVIRONMENTS.md)).

## Known limits

1. The limits of [RELEASE-2.5.0.md](RELEASE-2.5.0.md) still hold.
2. Sidebar counts and the top bar figure are read when a page opens; they do not update while a page stays open.
3. Dialogs are pages, not pop-ups, and results are shown as a notice at the top of the page, not as a toast. This keeps
   every action working without scripts.
4. The pages were checked in Chromium at 1920, 1366, 900 and 390 pixels wide. Firefox and Safari were not checked.
