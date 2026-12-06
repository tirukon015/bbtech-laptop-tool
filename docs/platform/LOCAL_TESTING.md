# Local testing: BBTECH Laptop Tools with the bbtech Inspection Hub

> **Subsystem reference.** The current system is described in [ARCHITECTURE.md](../ARCHITECTURE.md) (version 2.1.1), which
> wins where this document differs. Mentions of operator logins, an admin PIN, a Settings window or desktop-to-ITMS
> sending refer to versions before 2.0.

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

## 4. Departments, employees and a test USB

1. Dashboard → **Departments**: keep or add departments (e.g. `Laptop Service`, workflow HARDWARE).
2. Dashboard → **Employees**: register test employees and tick their departments.
3. Dashboard → **USB devices** → *Register a USB* (label, department) → its page → **Create enrollment code**
   (shown once, 15 minutes).
4. Copy `BBTech Laptop Tool.exe` to the USB stick (or, for a simulation, any empty folder) and start it. It opens
   **Activate this USB**: address `http://localhost:5080` (plain `http://` only for this PC), the code → **Activate**,
   then create the admin PIN. (For an existing enrolled folder: Dashboard → Activations → approve its computer.)
5. The app shows **Choose your department** (from the Hub after the first sync).

## 5. Inspect, finish, sync

1. Choose a department, run tests, **Save inspection** (Hardware) or **QC PASS / FAIL**.
2. **Who performed this inspection?** → choose an employee. Choose one from another department to see the
   **Department mismatch** warning (Go Back / Proceed Anyway).
3. The app returns to the department choice. The status bar shows the backup state; the Hub's Overview, Analytics
   (department vs operator) and the USB's page show the inspection with its receipt.
4. Activations: revoke the computer → the app shows "This computer was revoked" at its next sync; approve again to
   continue. Copying the folder to another stick holds the USB (accept it on the USB's page).
5. USB's page → **Create PIN reset code** → in the app, Settings → wrong PIN / *Use a reset code*.

## 6. What this does not test

Physical USB sticks and real formatting, a handheld QR scanner, ITMS staging, laptop models other than the
development PC, the Cloudflare/Nginx path (see `HUMAN_ASSISTANCE.md`).

## 7. Clean up

Stop `run-local.ps1` (Ctrl+C). To remove the test data:
`psql -h 127.0.0.1 -p 5433 -U bbtech -d postgres -c "DROP DATABASE bbtech_localtest"` and delete
`server\.local-test-admin.txt`.
