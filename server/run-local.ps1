<#
.SYNOPSIS
  Runs the bbtech Inspection Hub locally for development and testing.
.DESCRIPTION
  1. Uses PostgreSQL on 127.0.0.1:5433 if it is already running (native install); otherwise starts the
     Docker one (docker-compose.yml). The password is BBTECH_DB_PASSWORD from server\.env (git-ignored).
  2. Applies database migrations.
  3. Starts the Hub on http://localhost:5080 in the Development environment. Open http://localhost:5080/dashboard
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File server\run-local.ps1
  powershell -ExecutionPolicy Bypass -File server\run-local.ps1 -Database bbtech_localtest   # the local test database
  # first time only, to create a TEST administrator for that database:
  powershell -ExecutionPolicy Bypass -File server\local-test-setup.ps1 -Database bbtech_localtest
#>
param([int]$Port = 5080, [string]$Database = 'bbtech')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$envFile = Join-Path $here '.env'
if (-not (Test-Path $envFile)) { throw "Create server\.env from server\.env.example and set BBTECH_DB_PASSWORD." }
$pw = (Get-Content $envFile | Where-Object { $_ -like 'BBTECH_DB_PASSWORD=*' }) -replace '^BBTECH_DB_PASSWORD=', ''
if (-not $pw) { throw "BBTECH_DB_PASSWORD is empty in server\.env." }

$listening = $false
try { $t = New-Object Net.Sockets.TcpClient; $t.Connect('127.0.0.1', 5433); $listening = $t.Connected; $t.Close() } catch { }
if (-not $listening) {
    Push-Location $here
    try { docker compose up -d | Out-Host } finally { Pop-Location }
}

$env:ConnectionStrings__Postgres = "Host=127.0.0.1;Port=5433;Database=$Database;Username=bbtech;Password=$pw"
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project (Join-Path $here 'BBTech.Api') -- migrate
dotnet run --project (Join-Path $here 'BBTech.Api')
