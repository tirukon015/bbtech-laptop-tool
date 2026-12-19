# BBTech design system

One visual language for the BBTech Laptop Tool (WPF) and the bbtech Inspection Hub (server-rendered HTML). The two share
**tokens and rules**, not components. The values come from the BBTECH ITMS (Tracker) application, so all three read as one family.

| Implementation | File |
|---|---|
| Desktop tokens and control styles | `src/BBTech.LaptopTool/UI/Theme.xaml`; dark values in `UI/ThemeManager.cs` |
| Hub tokens and components | `server/BBTech.Api/Assets/hub.css` |
| Hub sign-in pages (adapted from the ITMS login) | `server/BBTech.Api/Assets/login.css` |

> **Hub 2.6.0:** the Inspection Hub has its own palette (sky blue and navy, from the BBTech logo), font and component
> set. They are described in [HUB-UI-2.6.md](HUB-UI-2.6.md). The tables below still describe the Laptop Tool (WPF).

## Colour

Colour means something or it is not used. Icons are neutral; never one colour per module or per test.

| Token | Light | Dark | Use |
|---|---|---|---|
| `bg` | `#FFFFFF` | `#0B0D10` | page |
| `surface` | `#FFFFFF` | `#14171C` | panels, tables, inputs |
| `surface-2` | `#F5F6F8` | `#1B1F26` | sidebar, table header, hover |
| `line` | `#E4E7EC` | `#272D36` | separators, panel borders |
| `line-strong` | `#CBD1DA` | `#3B434F` | input and button borders |
| `text` | `#111418` | `#E9ECF1` | body text |
| `muted` | `#5D6675` | `#98A1AF` | labels, secondary text (AA on every surface) |
| `accent` | `#2563EB` | `#2563EB` | primary button fill, active marker |
| `accent-text` | `#1D57D8` | `#6EA8FE` | links, active navigation text |
| `accent-soft` | `#EAF1FE` | `#16243F` | active navigation, selection |
| `good` / `good-soft` | `#15803D` / `#EDF9F1` | `#4ADE80` / `#10261A` | passed, healthy |
| `warn` / `warn-soft` | `#B45309` / `#FFF7E8` | `#FBBF24` / `#2B210E` | needs attention, pending |
| `bad` / `bad-soft` | `#B91C1C` / `#FEF1F1` | `#F87171` / `#2D1416` | failed, destructive |

Status is never colour alone: always an icon or mark **and** a word.

## Typography

Segoe UI on Windows; `"Segoe UI", system-ui, sans-serif` on the web. Monospace only for serials, hashes and codes.

| Role | Size / weight |
|---|---|
| Page title | 20 / 600 |
| Section title | 15 / 600 |
| Body, table cell, input | 13–14 / 400 |
| Label, caption | 12 / 400–600 |
| Key figure | 24 / 600 |

Nothing below 12 px. No all-caps except navigation group labels.

## Shape and space

Spacing steps 4, 8, 12, 16, 24. Corner radius 4 (controls) and 6 (panels, dialogs). Borders 1 px. Shadows only on things that
float (menus, dialogs). No gradients, except the sign-in brand panel carried over from ITMS.
A panel is never placed inside a panel: use a separator line or a heading.

## Sidebar

248 px expanded, 64 px icon-only. Logo and product name on top, grouped navigation in the middle (scrolls on its own), account, theme
and settings at the bottom. Active item: `accent-soft` background, `accent-text` label, 3 px accent bar at the left edge.
Icon-only mode shows the label as a tooltip. The choice is remembered. Below 900 px the Hub's sidebar becomes a drawer.

## Controls

* One **primary** button per task area; everything else is secondary (bordered) or a text link. Height 32, or 36 in dialogs.
* Destructive actions: red text on a bordered button, and they ask first, naming what will be affected.
* Every control has hover, pressed, disabled and a visible 2 px keyboard-focus state.
* Labels above inputs. Required fields marked `*`; errors appear next to the field and say how to fix it.
* Tables: header row on `surface-2`, 1 px row lines, numbers right-aligned, actions in the last column.

## States and wording

| State | Rule |
|---|---|
| Empty | Say what would be here and how to get it |
| Not known | "Not available". Never `0`, never blank |
| Loading | Say what is happening ("Reading hardware…") |
| Success | Confirm what was saved |
| Error | What happened, whether anything was lost, what to do next. Never exception text |

Plain words ("Waiting for backup", not `PENDING_UPLOAD`). Times are shown in the reporting time zone.
