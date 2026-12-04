<#
.SYNOPSIS
  Fake Sentinel gate on :8080 for building the pipelines without the real API (PL-12). WireMock answers
  POST /api/v1/deployments (201, id dep-test) and GET .../verification: Pending, Pending, then Passed (pass) or
  Failed (fail). Stop the real API first: both use port 8080.
.EXAMPLE
  .\scripts\fake-gate.ps1 pass
.EXAMPLE
  .\scripts\fake-gate.ps1 down
#>
param([Parameter(Position = 0)][ValidateSet('up', 'pass', 'fail', 'reset', 'down')][string]$Command = 'pass')
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Name = 'sentinel-fake-gate'
$Image = 'wiremock/wiremock:3.13.1'

function Start-Gate([string]$Mode) {
    docker rm -f $Name *> $null
    $mappings = Join-Path $Root "deploy/dev/fake-gate/$Mode"
    docker run -d --name $Name -p 8080:8080 -v "${mappings}:/home/wiremock:ro" $Image --disable-banner | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start the fake gate (is port 8080 in use?)' }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        try { Invoke-RestMethod http://localhost:8080/__admin/health -TimeoutSec 2 | Out-Null; Write-Host "Fake gate up on :8080 ($Mode)"; return } catch { Start-Sleep 1 }
    }
    throw 'Fake gate did not become ready in 30 s.'
}

switch ($Command) {
    { $_ -in 'up', 'pass' } { Start-Gate 'pass' }
    'fail' { Start-Gate 'fail' }
    'reset' { Invoke-RestMethod -Method Post http://localhost:8080/__admin/scenarios/reset | Out-Null; Write-Host 'Scenarios reset' }
    'down' { docker rm -f $Name | Out-Null; Write-Host 'Fake gate stopped' }
}
