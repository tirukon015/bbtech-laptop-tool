# Inspection Hub 2.6.0: the redesigned interface

The Hub's pages were rebuilt on one design system, following the layout and interaction patterns of the supplied
reference (the "Noria" admin application: a 38 second screen recording and two saved pages). Nothing of the reference
was copied: no code, text, logo or asset. The font, Urbanist, is published under the SIL Open Font License and is served
by the Hub itself.

Functions, addresses, API routes, business rules and the database are unchanged. This release contains no migration.

## What was taken from the reference

| Reference pattern | In the Hub |
|---|---|
| Floating dark sidebar with rounded corners, brand at the top, grouped items, one highlighted active item | Navy sidebar, BBTech logo, four groups (Overview, Operations, Insight, System), sky-blue active item |
| Count beside a sidebar item when something waits | Failed inspections today, USBs needing attention, changes waiting for approval. No count when there is nothing |
| Summary tile at the foot of the sidebar | Today's inspections with a passed/failed bar, active and synced USBs |
| Account area at the foot of the sidebar | Initials, name, role, sign-out |
| Top bar: search, live status, theme, primary action | Search of the inspection history, "N of M USBs synced today", Light/Dark/Auto, "New" with five common tasks |
| Page head: breadcrumb, large title, one-line description | The same on every page, built by the shell from the page's own heading |
| Underlined tabs under the page head | Each section's pages |
| Settings: a list beside the page | System Settings: 13 pages in four groups beside the page |
| Dashboard: one large card with figures above a chart, cards beside and below | Inspections (five figures and trend), Needs attention, Recent inspections, Workflow & QC, Quick access |
| Connections: one card per connected app with a status pill | API & Environments: one card per profile with environment, address, credential state and connection state |
| Runs: a wide table in a card with soft status pills | Every table |
| Soft pills with an icon for states | Passed, Failed, Incomplete, Not tested, Active, Disabled and the others |
| Segmented period buttons | Today, Yesterday, This week, This month, This year |

Not taken: the reference's animated page transitions, sparklines in every card and the assistant page. They add weight
or have no counterpart in the Hub.

## Colours

From the BBTech logo: sky blue for the identity, navy for the frame.

| Token | Light | Dark | Use |
|---|---|---|---|
| `sky` | `#20A9D6` | `#20A9D6` | active navigation, focus ring, highlights |
| `accent` | `#0C7FAB` | `#1593C4` | primary buttons (white text passes AA) |
| `accent-text` | `#0A709A` | `#5CC4E8` | links |
| `accent-soft` | `#E2F3FA` | `#113447` | selection, focus halo |
| `side-bg` | `#102536` | `#0B1A26` | sidebar |
| `bg` | `#F1F5F8` | `#0A141D` | page |
| `surface` | `#FFFFFF` | `#12202C` | cards, tables, inputs |
| `surface-2` | `#F4F7FA` | `#172836` | tiles inside cards, row hover |
| `line` / `line-strong` | `#DFE7ED` / `#C6D2DC` | `#22384A` / `#33506A` | card borders / control borders |
| `text` / `muted` | `#0F2231` / `#566878` | `#E6EEF4` / `#9BB0C0` | text |
| `good` | `#17703F` on `#E6F5EC` | `#5FD08E` on `#11301F` | passed, healthy, active |
| `warn` | `#955A00` on `#FDF3DF` | `#F0BB4F` on `#33270D` | pending, needs attention |
| `bad` | `#AB2F22` on `#FCEBE8` | `#F58A7A` on `#3A1814` | failed, blocked, destructive |
| neutral pill | `muted` on `well` | the same | not tested, unknown, inactive |

Blue is for actions, the active item and focus. A figure is coloured only when it is itself a judgement (passed,
failed, incomplete) and not zero.

## Components

All in `server/BBTech.Api/Assets/hub.css`; the shell is in `DashboardWeb.cs` (`Page`, `TopBar`, `NavHtml`, `Decorate`).

| Component | Class | Notes |
|---|---|---|
| Card | `.card`, `.cardhead` | 20 px radius, hairline border, soft shadow |
| Card grid | `.board` with `.w3` to `.w8` | 12 columns from 1100 px, one column below |
| Figures | `.metrics` > `.fig` | inside a card; `.grid` > `.fig` on Reports |
| Small tiles | `.kv` | a number and a label, each a link |
| Summary line | `.statline` | counts above a list of cards |
| Connection card | `.conns` > `.conn` | API profiles |
| List rows | `ul.rows` | recent inspections |
| Alerts | `ul.attn` | Needs attention |
| Table | `.tablewrap` > `table` | a card; scrolls inside itself; find, sort, page and CSV from `hub.js` |
| Pill | `.pill`, `.ok`, `.warn`, `.bad` | from `HubPages.Status` |
| Tag, environment | `.tag`, `.env`, `.env-production` and others | |
| Buttons | `button`, `a.btn`, `.primary`, `form.danger` | 38 px, 12 px radius |
| Inputs | `input`, `select`, `textarea` | 38 px, sky focus ring |
| Form panel | `form.block` | a card |
| Tabs / settings list | `nav.tabs` / `.split` + `nav.subnav` | |
| Period buttons | `.periods` | |
| Confirmation | `.confirm`, `.confirm.danger` | a page, not a pop-up: works without scripts |
| Notice | `.notice.good`, `.notice.bad` | result of the last action |
| Empty state | `.empty` | |
| Menu | `details.menu` | no script needed |
| Dialog (2.7.0) | `dialog.ask`, `.danger` | built by `hub.js` from a form's `data-confirm`; Escape and Cancel change nothing |
| Message (2.7.0) | `.toasts` > `.toast` | built by `hub.js` from the page's `.notice`; a refusal keeps `role="alert"` and stays |
| Trend line (2.7.0) | `svg.spark` | `DashboardPages.Spark`; one text label, no axes |
| Outcome chart (2.7.0) | `.chart.outcome`, `.legend` | passed, failed, incomplete stacked; numbers in the table below it |

## Performance

| Measure | Value |
|---|---|
| Stylesheet | one file, about 30 KB before compression |
| Script | one deferred file, about 8 KB, unchanged; every page works without it |
| Font | one variable WOFF2, 28 KB, cached for a year by content address |
| Icons | inline SVG, no icon font, no image requests |
| Charts | SVG drawn on the server; no chart library |
| Animation | 140 ms transitions on hover, focus, page change, dialog and message; none with "reduce motion" |
| Requests per page | page, stylesheet, script, font, logo; the last four from cache after the first page |
| Extra database work | one query per page for the sidebar and top bar figures |

No framework, no build step, no blur, no gradients that repaint (the page background is one fixed gradient).

## Feature preservation

Checked by `HubMinimalUiTests.EveryEarlierPage_StillOpens_AndIsReachableFromItsSection` (every page the Hub had in
2.4.2 opens and is reachable from the sidebar or a section's tabs) and by the unchanged tests of each feature.

| Area | State |
|---|---|
| All 33 pages and their addresses | kept |
| All forms and their fields | kept; markup unchanged apart from two anchors |
| `/v2` API routes and admin API | untouched |
| QC rules, mandatory tests, revision counting, reporting time zone | untouched |
| USB lifecycle (suspend, mark lost, retire, revoke, block a computer) with confirmation pages | kept |
| API & Environments (profiles, credentials, test, default, per-USB profile, one ITMS path) | kept; profiles shown as cards |
| Content security policy | `font-src 'self'` added; still no inline styles or scripts |
| Database | no migration |

Changed on purpose: the Dashboard again shows recent inspections and the QC state (asked for), as cards that lead to
the full pages; figure labels start with a capital letter; the Settings page no longer says ITMS is configured in the
server's environment file.
