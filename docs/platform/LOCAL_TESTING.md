# Local testing: BBTECH Laptop Tools with the bbtech Inspection Hub

Everything here runs on one Windows PC with **test-only** data. Nothing touches production, ITMS or DNS.
Every command and address below was run and checked on the development PC on 2026-12-05.

## 1. Prerequisites

| Need | Notes |
|---|---|
| Windows 10/11, .NET SDK 8+ | `dotnet --version` |
| PostgreSQL on `127.0.0.1:5433` | The development cluster (`C:\Users\<you>\bbtech-dev-pg\data`; start it after a reboot with `pg_ctl -D <data> -o "-p 5433 -c listen_addresses=127.0.0.1" start`), or Docker (`server\docker-compose.yml`, started by `run-local.ps1` when nothing listens on 5433) |
| `server\.env` | `BBTECH_DB_PASSWORD=…` (git-ignored, local only) |
| Git Bash (optional) | For the deployment scripts in `deploy/inspection-hub/` |

## 2. Build the desktop app (EXE)

```powershell
dotnet build src\BBTech.LaptopTool\BBTech.LaptopTool.csproj -c Release
```

Output: `src\BBTech.LaptopTool\bin\Release\net472\BBTech Laptop Tool.exe` (about 2.3 MB).

That build does **not** contain the third-party tools (HD Sentinel, BatteryInfoView, Free PC Audit, speaker video).
The full single-file release (about 48 MB) needs the toolkit ZIP once:

```powershell
powershell -ExecutionPolicy Bypass -File build\import-toolkit.ps1 -Zip "C:\path\to\TEST-Laptop.zip"
powershell -ExecutionPolicy Bypass -File build\build.ps1      # tests + EXE → dist\release\BBTech Laptop Tool.exe
```

To check a theme without changing settings: `$env:BBTECH_THEME = "Dark"` before starting the EXE.

## 3. Start the Hub on a test database

One time, creates the database `bbtech_localtest` and the **test-only** administrator `localadmin` with a random
password written to `server\.local-test-admin.txt` (git-ignored, never printed):

```powershell
powershell -ExecutionPolicy Bypass -File server\local-test-setup.ps1
```

Every time:

```powershell
powershell -ExecutionPolicy Bypass -File server\run-local.ps1 -Database bbtech_localtest
```

* Dashboard: **http://localhost:5080/dashboard** (sign in as `localadmin`, password from the file above)
* Health: http://localhost:5080/health → `{"status":"ok","service":"bbtech Inspection Hub"}`
* Check (Git Bash): `deploy/inspection-hub/healthcheck.sh http://localhost:5080` (the Host-filter line fails in
  Development by design, K10)

## 4. Register a test USB

1. Dashboard → **USBs** → *Register a USB* (label, department). The Hub creates the next id, e.g. `BBT-USB-0001`.
   No key is shown.
2. On that USB's page → **Create enrollment code**. The 12-character code is shown once and expires in 15 minutes.
3. Copy `BBTech Laptop Tool.exe` to the USB stick (or, for a simulation, any empty folder) and start it there.
4. Choose an employee and department, then sidebar → **USB & Sync** → **Recovery** tab: address
   `http://localhost:5080`, the code → **Enroll and restore**. (Plain `http://` is accepted only for this PC itself;
   every other address must be `https://`.)
5. The USB's page in the Hub now shows generation 2 and its first sync. A second code for the same USB gives it a
   new credential and stops the old one.

Use two folders (two USB ids) to see per-USB figures.

## 5. Inspect, sync and see the results

1. **Hardware** (sidebar): the six default cards, four per row; Advanced Testing below. Run tests, then
   **Save inspection**. Results: Passed, Warning, Failed, Could not check, Not tested; missing tests → Incomplete.
2. **QC Inspection / Software** is independent: no Hardware handover needed.
3. **USB & Sync → Status & sync**: records, backed up (receipt verified), waiting, last backup → **Sync now**.
4. Dashboard: **Overview** (total inspections and unique laptops separately, Kuala Lumpur calendar, Monday weeks),
   **Analytics**, **Sync**, **USBs → the USB**, **ITMS** (relay is off: queued only, nothing sent).
5. **USB & Sync → Before formatting** shows what would be lost; after "formatting" (empty the folder), enroll with
   a new code to restore the history from the Hub.

## 6. What this does not test

Physical USB sticks and real formatting, a handheld QR scanner, ITMS staging, laptop models other than the
development PC, the Cloudflare/Nginx path (see `HUMAN_ASSISTANCE.md`).

## 7. Clean up

Stop `run-local.ps1` (Ctrl+C). To remove the test data:
`psql -h 127.0.0.1 -p 5433 -U bbtech -d postgres -c "DROP DATABASE bbtech_localtest"` and delete
`server\.local-test-admin.txt`.
