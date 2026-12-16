<#
.SYNOPSIS
  Deploy PaymentsApi to staging or production (PL-13). Windows twin of deploy/deploy.sh.
.EXAMPLE
  .\deploy\deploy.ps1 staging sha-1a2b3c4 1.4.2
#>
param(
    [Parameter(Mandatory)][ValidateSet('staging', 'production')][string]$Environment,
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Version,
    [int]$TimeoutSeconds = 60,
    [ValidateSet('always', 'missing', 'never')][string]$Pull = 'always',
    # Recreate the app even when the tag is unchanged (demo-reset: leaked connections go away with the process).
    [switch]$Recreate
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$cfg = @{
    staging    = @{ File = 'deploy/compose.staging.yml'; Project = 'payments-staging'; Port = $(if ($env:PAYMENTS_STAGING_PORT) { $env:PAYMENTS_STAGING_PORT } else { 5101 }) }
    production = @{ File = 'deploy/compose.prod.yml'; Project = 'payments-prod'; Port = $(if ($env:PAYMENTS_PRODUCTION_PORT) { $env:PAYMENTS_PRODUCTION_PORT } else { 5201 }) }
}[$Environment]

. (Join-Path $Root 'scripts/lib/repo.ps1')
$env:GH_OWNER = Get-SentinelOwner
$env:PAYMENTS_TAG = $Tag
$env:PAYMENTS_VERSION = $Version
# cd.yml tags images <version>-<short sha>; /version then reports that commit.
$env:PAYMENTS_COMMIT = if ($Tag -match '-([0-9a-f]{7,40})$') { $Matches[1] } else { '' }

docker network inspect sentinel-net *> $null
if ($LASTEXITCODE -ne 0) { docker network create sentinel-net | Out-Null }

$sw = [Diagnostics.Stopwatch]::StartNew()
Write-Host "Deploying payments-api:$Tag ($Version) to $Environment"
$compose = @('compose', '-p', $cfg.Project, '-f', (Join-Path $Root $cfg.File))
$extra = @()
if ($Recreate) { docker @compose up -d --wait payments-db; $extra = @('--force-recreate', '--no-deps', 'payments-api') }
docker @compose up -d --wait --pull $Pull @extra
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed for $Environment" }

# Deep-end S7: only pass once the NEW container answers with the new version.
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ($true) {
    try {
        $r = Invoke-RestMethod -Uri "http://127.0.0.1:$($cfg.Port)/version" -TimeoutSec 3
        $reported = if ($r -is [string]) { $r.Trim() } else { $r.version }
        if ($reported -eq $Version) { break }
    } catch { }
    if ((Get-Date) -gt $deadline) { throw "Timed out after $TimeoutSeconds s: $Environment does not report version $Version" }
    Start-Sleep -Seconds 1
}
Write-Host ("{0} is on {1} after {2:n0}s" -f $Environment, $Version, $sw.Elapsed.TotalSeconds)
