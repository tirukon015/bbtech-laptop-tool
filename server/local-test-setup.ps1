<#
.SYNOPSIS
  One-time setup of a LOCAL TEST database and a TEST administrator for the bbtech Inspection Hub.
.DESCRIPTION
  TEST ONLY. Never run against a production database.
  - Creates the database (default bbtech_localtest) on 127.0.0.1:5433 if it does not exist, and migrates it.
  - Creates the test user "localadmin" (Super Admin) and gives it a randomly generated dashboard password.
  - The password is written ONLY to server\.local-test-admin.txt (git-ignored) and is never printed.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File server\local-test-setup.ps1
  powershell -ExecutionPolicy Bypass -File server\run-local.ps1 -Database bbtech_localtest
  # then sign in at http://localhost:5080/dashboard as localadmin with the password from server\.local-test-admin.txt
#>
param([string]$Database = 'bbtech_localtest', [string]$User = 'localadmin')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if ($Database -notmatch '^bbtech_[a-z0-9_]*test[a-z0-9_]*$') { throw "Test databases only: the name must start with bbtech_ and contain 'test'." }
$pw = (Get-Content (Join-Path $here '.env') | Where-Object { $_ -like 'BBTECH_DB_PASSWORD=*' }) -replace '^BBTECH_DB_PASSWORD=', ''
if (-not $pw) { throw "BBTECH_DB_PASSWORD is missing from server\.env." }

$psql = Get-ChildItem 'C:\Program Files\PostgreSQL\*\bin\psql.exe' -ErrorAction SilentlyContinue | Select-Object -Last 1
if (-not $psql) { throw "psql.exe not found; create the database $Database yourself, then run this again." }
$env:PGPASSWORD = $pw
try {
    $exists = & $psql.FullName -h 127.0.0.1 -p 5433 -U bbtech -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$Database'"
    if ($exists -ne '1') { & $psql.FullName -h 127.0.0.1 -p 5433 -U bbtech -d postgres -c "CREATE DATABASE $Database" | Out-Null; "Created database $Database." }
    else { "Database $Database already exists." }
} finally { Remove-Item Env:PGPASSWORD }

$env:ConnectionStrings__Postgres = "Host=127.0.0.1;Port=5433;Database=$Database;Username=bbtech;Password=$pw"
$api = Join-Path $here 'BBTech.Api'
dotnet run --project $api -- create-user $User "Local Test Admin" "Super Admin"
if ($LASTEXITCODE -ne 0) { throw "create-user failed." }

$bytes = New-Object byte[] 18; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$testPassword = 'test-' + ([Convert]::ToBase64String($bytes) -replace '[+/=]', 'x')
$OutputEncoding = New-Object Text.UTF8Encoding $false   # no byte-order mark on the piped password
$testPassword | dotnet run --project $api -- set-dashboard-password $User
if ($LASTEXITCODE -ne 0) { throw "set-dashboard-password failed." }
$file = Join-Path $here '.local-test-admin.txt'
Set-Content -Path $file -Value @("# TEST-ONLY credentials for the local database $Database. Not for production.", "user=$User", "password=$testPassword") -Encoding ascii
"Test administrator '$User' is ready. Its password is in server\.local-test-admin.txt (git-ignored)."
