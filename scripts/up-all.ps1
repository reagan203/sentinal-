<#
.SYNOPSIS
  Starts everything for the demo (PL-13): sentinel-net, dev infra (postgres, collector, prometheus), PaymentsApi
  staging and production on the last known good tag, and the containerised Sentinel stack; then smoke-tests both
  environments.
.PARAMETER Tag
  PaymentsApi image tag. Default: PAYMENTS_GOOD_TAG from .env, else v1.4.1.
.PARAMETER Version
  Version the containers report. Default: PAYMENTS_GOOD_VERSION from .env, else 1.4.1.
.PARAMETER SkipSentinel
  Leave Sentinel to `dotnet run` (scripts/dev.ps1 api / worker) instead of containers.
.EXAMPLE
  .\scripts\up-all.ps1
.EXAMPLE
  .\scripts\up-all.ps1 -Tag stub -Version 1.4.1 -Pull never -SkipSentinel
#>
param(
    [string]$Tag,
    [string]$Version,
    [ValidateSet('always', 'missing', 'never')][string]$Pull = 'always',
    [string]$EnvFile = '.env',
    [switch]$SkipSentinel
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$EnvPath = if ([IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $Root $EnvFile }
# The containerised API runs as Demo and refuses the .env.example secrets (PL-19), so a new env file gets fresh ones.
$ExampleSecretNames = 'POSTGRES_PASSWORD', 'COLLECTOR_TOKEN', 'SENTINEL_JWT_KEY', 'SENTINEL_PIPELINE_TOKEN', 'SENTINEL_SEED_PASSWORD'
if (-not (Test-Path $EnvPath)) {
    $fresh = @{}
    foreach ($line in & (Join-Path $PSScriptRoot 'new-secrets.ps1') 6>$null) {
        $name, $value = "$line" -split '=', 2
        if ($ExampleSecretNames -contains $name) { $fresh[$name] = $value }
    }
    $lines = foreach ($line in Get-Content (Join-Path $Root '.env.example')) {
        $name = ($line -split '=', 2)[0]
        if ($fresh.ContainsKey($name)) { "$name=$($fresh[$name])" } else { $line }
    }
    [IO.File]::WriteAllLines($EnvPath, [string[]]$lines)
    Write-Host "Created $EnvPath from .env.example with fresh secrets (scripts/new-secrets.ps1)"
}
foreach ($line in Get-Content $EnvPath) {
    if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
    $name, $value = $line -split '=', 2
    if (-not [Environment]::GetEnvironmentVariable($name.Trim(), 'Process')) {
        [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), 'Process')
    }
}
if (-not $SkipSentinel) {
    $example = @{}
    foreach ($line in Get-Content (Join-Path $Root '.env.example')) { if ($line -match '^([A-Z_]+)=(.+)$') { $example[$Matches[1]] = $Matches[2] } }
    $stale = @($ExampleSecretNames | Where-Object { [Environment]::GetEnvironmentVariable($_, 'Process') -eq $example[$_] })
    if ($stale.Count -gt 0) { throw "$($stale -join ', ') still have the .env.example values; the Demo API refuses them. Run .\scripts\new-secrets.ps1 and update $EnvFile." }
}
if (-not $Tag) { $Tag = if ($env:PAYMENTS_GOOD_TAG) { $env:PAYMENTS_GOOD_TAG } else { 'v1.4.1' } }
if (-not $Version) { $Version = if ($env:PAYMENTS_GOOD_VERSION) { $env:PAYMENTS_GOOD_VERSION } else { '1.4.1' } }

function Invoke-Step([string]$Name, [scriptblock]$Block) {
    Write-Host "== $Name" -ForegroundColor Cyan
    & $Block
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)" }
}

docker network inspect sentinel-net *> $null
if ($LASTEXITCODE -ne 0) { docker network create sentinel-net | Out-Null; Write-Host 'Created docker network sentinel-net' }

$dev = @('compose', '-f', (Join-Path $Root 'docker-compose.dev.yml'), '--env-file', $EnvPath)
Invoke-Step 'Dev infra' { docker @dev up -d --wait postgres prometheus otel-collector }

Invoke-Step "Staging ($Tag / $Version)" { & (Join-Path $Root 'deploy/deploy.ps1') staging $Tag $Version -Pull $Pull; $global:LASTEXITCODE = 0 }
Invoke-Step "Production ($Tag / $Version)" { & (Join-Path $Root 'deploy/deploy.ps1') production $Tag $Version -Pull $Pull; $global:LASTEXITCODE = 0 }

if (-not $SkipSentinel) {
    $env:SENTINEL_GIT_SHA = (git -C $Root rev-parse --short HEAD)
    $sentinel = @('compose', '-f', (Join-Path $Root 'deploy/compose.sentinel.yml'), '--env-file', $EnvPath)
    Invoke-Step 'Sentinel (migrate, seed, api, worker, web)' { docker @sentinel up -d --build --wait sentinel-api sentinel-worker sentinel-seed sentinel-web }
}

Invoke-Step 'Smoke: staging' { & (Join-Path $Root 'deploy/smoke.ps1') staging }
Invoke-Step 'Smoke: production' { & (Join-Path $Root 'deploy/smoke.ps1') production }

docker ps --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"
Write-Host 'All up.' -ForegroundColor Green
