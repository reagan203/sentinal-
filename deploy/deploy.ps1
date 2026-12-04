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
    [ValidateSet('always', 'missing', 'never')][string]$Pull = 'always'
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$cfg = @{
    staging    = @{ File = 'deploy/compose.staging.yml'; Project = 'payments-staging'; Port = 5101 }
    production = @{ File = 'deploy/compose.prod.yml'; Project = 'payments-prod'; Port = 5201 }
}[$Environment]

if (-not $env:GH_OWNER) { $env:GH_OWNER = 'reagan203' }
$env:PAYMENTS_TAG = $Tag
$env:PAYMENTS_VERSION = $Version

docker network inspect sentinel-net *> $null
if ($LASTEXITCODE -ne 0) { docker network create sentinel-net | Out-Null }

$sw = [Diagnostics.Stopwatch]::StartNew()
Write-Host "Deploying payments-api:$Tag ($Version) to $Environment"
docker compose -p $cfg.Project -f (Join-Path $Root $cfg.File) up -d --wait --pull $Pull
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed for $Environment" }

# Deep-end S7: only pass once the NEW container answers with the new version.
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ($true) {
    try {
        $r = Invoke-RestMethod -Uri "http://localhost:$($cfg.Port)/version" -TimeoutSec 3
        $reported = if ($r -is [string]) { $r.Trim() } else { $r.version }
        if ($reported -eq $Version) { break }
    } catch { }
    if ((Get-Date) -gt $deadline) { throw "Timed out after $TimeoutSeconds s: $Environment does not report version $Version" }
    Start-Sleep -Seconds 1
}
Write-Host ("{0} is on {1} after {2:n0}s" -f $Environment, $Version, $sw.Elapsed.TotalSeconds)
