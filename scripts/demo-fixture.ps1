<#
.SYNOPSIS
  Fixture mode, the third demo fallback (PL-20, SRS 19): no GitHub, no PaymentsApi, no LLM calls.
.DESCRIPTION
  Starts the dev infrastructure (Postgres, Collector, Prometheus), migrates and seeds, then runs the API and the
  worker with DOTNET_ENVIRONMENT=Fixture (src/Sentinel.*/appsettings.Fixture.json: every external adapter Fake,
  the LLM on recorded responses). The UI shows "simulated". -Replay plays INC-1042 into the UI through the real
  event pipeline.
  API and worker run in their own windows; close them to stop.
.EXAMPLE
  .\scripts\demo-fixture.ps1 -Replay
#>
param([switch]$Replay, [double]$Speed = 10)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$dev = Join-Path $PSScriptRoot 'dev.ps1'

& $dev up
& $dev wait
& $dev migrate
& $dev seed

foreach ($app in 'api', 'worker') {
    Start-Process powershell -ArgumentList '-NoExit', '-Command', "`$env:DOTNET_ENVIRONMENT='Fixture'; `$env:ASPNETCORE_ENVIRONMENT='Fixture'; & '$dev' $app"
}

$deadline = (Get-Date).AddSeconds(90)
while ($true) {
    try { Invoke-WebRequest http://localhost:8080/health -UseBasicParsing -TimeoutSec 2 | Out-Null; break }
    catch { if ((Get-Date) -gt $deadline) { throw 'API did not start within 90 s; check its window.' }; Start-Sleep 1 }
}
Write-Host 'Fixture mode: API http://localhost:8080 (simulated), worker running.' -ForegroundColor Green

if ($Replay) {
    Invoke-RestMethod -Method Post "http://localhost:8080/api/v1/dev/replay/INC-1042?speed=$Speed" | Out-Null
    Write-Host "Replaying INC-1042 at ${Speed}x."
}
