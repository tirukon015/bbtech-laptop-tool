# Performance: Inspection Hub 2.10.0 compared with 2.9.0

Measured on 2026-12-19. All figures were measured; none are estimates. Where a target was not met, it says so.

## Test conditions

| | |
|---|---|
| Server | Intel Core i5-10500 (6 cores, 12 threads), 7 GB RAM, shared with other services (swap was full during the tests) |
| Database | PostgreSQL 18 in a container on the same machine |
| Hub | Release build, self-contained, one instance; 2.9.0 and 2.10.0 measured one at a time on the same database |
| Data set | Copy of production plus synthetic volume: 60,004 inspections, 360,000 test results, 12,002 laptops, 207 USBs |
| Browser | Chromium 131 headless, 70 ms added round trip and 20 Mbps (close to the real path through Cloudflare, about 65 ms) |
| Server time | The Hub's own `Server-Timing` header (time inside the application), median of 5 warm requests |
| Cold | The first request of each page right after the Hub started (empty caches) |

Production was not used for any load test. The production figures below are read from the web server's log of real use.

## Targets

| Target | Result |
|---|---|
| Typical API under 300 ms | Met. Real saves and API calls in production: median 18 ms, 95 % under 54 ms (1,259 requests, 13 to 19 Dec). |
| Dashboard data under 500 ms | Met. Slowest page at volume: Testing analytics for a whole year, 167 ms server time. |
| Navigation under 1 s | Met. Clicks between Hub pages: 35 to 137 ms in the browser at 70 ms round trip. |
| Saves under 500 ms | Met. Renaming a USB: 3 to 8 ms server time. Real saves in production: at most 439 ms (a hardware snapshot upload). Sign-in takes about 270 ms on purpose: the password check is deliberately slow. |
| No freezing | Met for the pages changed. Long tasks (over 50 ms on the browser's main thread): Laptop status 81 to 0, ITMS delivery 59 to 0. Sync & backup still has 55 (unchanged, see Limits). |

## Root causes found and fixed

1. **Lists drew up to 500 rows at once.** Laptop status (246 KB, 9,349 page elements) and ITMS delivery (359 KB, 8,753
   elements) took the browser 60 to 80 long tasks to lay out. Now 100 rows per page with page links.
2. **Every click waited for a full new page.** The Hub now uses speculation rules: a Hub link is fetched when the
   pointer rests on it (moderate eagerness), so the click usually finds the page ready. Sign-in, sign-out, theme, CSV
   downloads and links marked `data-noprefetch` are never prefetched.
3. **A cross-fade on every page change** added about 140 ms of animation. Removed.
4. **No limit on database connections.** At 50 simultaneous users 2.9.0 used all 100 connections of the shared
   PostgreSQL server, so other services on it were refused ("too many clients"). 2.10.0 holds at most 40 unless the
   connection string sets its own limit.

## Server time at volume (60,004 inspections)

| Page | 2.9.0 cold | 2.10.0 cold | 2.9.0 warm | 2.10.0 warm | Size 2.9.0 | Size 2.10.0 |
|---|---|---|---|---|---|---|
| Dashboard | 149 ms | 76 ms | 21 ms | 22 ms | 32 KB | 32 KB |
| Dashboard, this year | 131 ms | 106 ms | 98 ms | 101 ms | 64 KB | 64 KB |
| Inspection history | 59 ms | 42 ms | 36 ms | 37 ms | 134 KB | 134 KB |
| Laptop status | 37 ms | 31 ms | 22 ms | 24 ms | 246 KB | 64 KB |
| ITMS delivery | 80 ms | 68 ms | 63 ms | 63 ms | 359 KB | 83 KB |
| USB devices | 13 ms | 20 ms | 6 ms | 7 ms | 22 KB | 28 KB |
| Testing analytics, this year | 183 ms | 156 ms | 155 ms | 167 ms | 20 KB | 20 KB |
| Performance, this year | 161 ms | 146 ms | 166 ms | 161 ms | 63 KB | 63 KB |
| Sync & backup | 38 ms | 37 ms | 30 ms | 32 ms | 170 KB | 170 KB |
| All 52 pages together | 1,925 ms | 1,602 ms | 1,202 ms | 1,222 ms | | |

Server time was already low in 2.9.0. Warm differences of a few milliseconds are within run-to-run variation. The
USB devices page does a little more work (it now works out each USB's ITMS readiness) and stays under 10 ms.

## In the browser (70 ms round trip, 20 Mbps)

| Page | 2.9.0 load | 2.10.0 load | Page elements | Long tasks |
|---|---|---|---|---|
| Laptop status | 261 ms | 139 ms | 9,349 to 2,152 | 81 to 0 |
| ITMS delivery | 286 ms | 162 ms | 8,753 to 1,956 | 59 to 0 |

| Click | 2.9.0 | 2.10.0 |
|---|---|---|
| Dashboard to Inspection history | 134 to 190 ms | 115 ms |
| Inspection history to USB devices | | 85 ms |
| USB devices to Performance | | 58 ms |
| Performance to System Settings | | 35 ms |
| System Settings back to Dashboard | | 43 ms |

Style sheet, script and font come from the browser cache (0 bytes transferred after the first page). Each click
loads one document.

## Many users at once (same machine, 30 s, 12-page mix, no pauses between requests)

| Users | 2.9.0 median / 95 % / 99 % / slowest | 2.10.0 median / 95 % / 99 % / slowest | Errors |
|---|---|---|---|
| 10 | 45 / 154 / 199 ms | 45 / 159 / 205 ms | none |
| 25 | 121 / 371 / 607 / 1,022 ms | 123 / 366 / 626 / 1,136 ms | none |
| 50 | 214 / 950 / 1,612 / 2,678 ms | 253 / 724 / 1,380 / 2,046 ms | none, but 2.9.0 took all 100 database connections |

Both versions served about 155 pages per second; the limit is the processor. 50 users clicking without pause is far
above real use: the busiest minute in the production log had 83 requests, about 1.4 per second.

## Real use in production (web server log, 13 to 19 Dec 2026)

| | Requests | Median | 95 % | Slowest |
|---|---|---|---|---|
| Hub pages | 235 | 13 ms | 54 ms | 364 ms |
| Saves and USB API calls | 1,259 | 18 ms | 54 ms | 439 ms |

These times are measured by the web server on the Hub machine. Each request from outside also crosses Cloudflare,
about 65 ms each way in total from the office.

## Laptop Tool

One waste was found in the production log and removed: after every saved test, a Hub-registered USB sent its whole
older (`/v1`) queue to the Hub, which refused it every time (23 refused uploads, up to 1.1 s each, plus 34 refused
configuration and history requests). 2.10.0 does not make these calls for a registered USB. Laptop Tool start-up and
detection were not re-measured on real laptops (see the issue register, PERF-07).

## Limits not fixed in this release

* Testing analytics and Performance for a whole year take 150 to 170 ms of server time: a full-year join over
  250,000 test rows (67 ms in the database, all from memory). No index helps; daily summary tables would.
* Sync & backup draws 170 KB and 4,867 page elements (55 long tasks in the browser). It will get paging like the
  other lists.
* The round trip through Cloudflare (about 65 ms) is outside the Hub.

## How to repeat

The scripts are not in the repository (they use a copy of production data). The method: restore a copy into a
separate PostgreSQL, add volume, start each version on its own port, sign in with a test account that exists only in
the copy, request every page 5 times and read `Server-Timing`; Chromium with network emulation for the browser
figures; a fixed number of parallel clients for concurrency.
