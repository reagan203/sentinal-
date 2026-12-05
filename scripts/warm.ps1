<#
.SYNOPSIS
  Warms caches before a demo or rehearsal (PL-19 pipeline speed, PL-20).
.DESCRIPTION
  1. Pre-pulls every image the compose files and the sandbox use.
  2. Rebuilds the sandbox image if the PaymentsApi restore inputs changed (build-sandbox-image.ps1 is a no-op
     when the hash tag already exists).
  3. Runs one sandbox dry run (the image's test script with --help) so the image layers are hot.
  4. Hits each API read route once so the first demo click is not a cold JIT.
  5. Refreshes the repo mirror the worker clones from, when SENTINEL_REPO_MIRROR points at one.
.EXAMPLE
  .\scripts\warm.ps1
.EXAMPLE
  .\scripts\warm.ps1 -SkipPull -ApiUrl http://localhost:8080
#>
param(
    [string]$ApiUrl = $(if ($env:SENTINEL_URL) { $env:SENTINEL_URL } else { 'http://localhost:8080' }),
    [switch]$SkipPull,
    [switch]$SkipSandbox
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$sw = [Diagnostics.Stopwatch]::StartNew()

function Step([string]$Name, [scriptblock]$Block) {
    $t = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "== $Name" -ForegroundColor Cyan
    try { & $Block } catch { Write-Host "   WARN $($_.Exception.Message)" -ForegroundColor Yellow }
    Write-Host ("   {0:n1} s" -f $t.Elapsed.TotalSeconds)
}

Step 'Pull images' {
    if ($SkipPull) { Write-Host '   skipped'; return }
    $images = [Collections.Generic.HashSet[string]]::new()
    $files = 'docker-compose.dev.yml', 'deploy/compose.sentinel.yml', 'deploy/compose.staging.yml', 'deploy/compose.prod.yml'
    foreach ($f in $files) {
        foreach ($line in Get-Content (Join-Path $Root $f)) {
            # Only fixed public images; ones with ${...} are built locally or come from GHCR via deploy.ps1.
            if ($line -match '^\s*image:\s*([^\s$#]+)\s*$') { [void]$images.Add($Matches[1]) }
        }
    }
    foreach ($line in Get-Content (Join-Path $Root 'deploy/sandbox/Dockerfile')) {
        if ($line -match '^ARG SDK_IMAGE=(\S+)') { [void]$images.Add($Matches[1]) }
    }
    foreach ($df in 'src/Sentinel.Api/Dockerfile', 'src/Sentinel.Worker/Dockerfile') {
        foreach ($line in Get-Content (Join-Path $Root $df)) { if ($line -match '^FROM\s+(\S+)') { [void]$images.Add($Matches[1]) } }
    }
    foreach ($image in $images) {
        Write-Host "   $image"
        docker pull --quiet $image | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host "   could not pull $image" -ForegroundColor Yellow }
    }
}

Step 'Sandbox image' {
    if ($SkipSandbox) { Write-Host '   skipped'; return }
    if (-not (Test-Path (Join-Path $Root 'demo/PaymentsApi/*.sln*'))) { Write-Host '   demo/PaymentsApi has no solution yet (Dev 3); skipped'; return }
    & (Join-Path $PSScriptRoot 'build-sandbox-image.ps1')
    docker run --rm --network none --read-only --user 10001 --tmpfs /tmp sentinel-sandbox-payments:current dotnet --version | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sandbox dry run failed" }
    Write-Host '   dry run ok'
}

Step 'API routes (JIT)' {
    $routes = '/health', '/api/v1/version', '/api/v1/environments', '/api/v1/incidents?page=1&pageSize=5', '/api/v1/projects'
    foreach ($r in $routes) {
        try { Invoke-WebRequest -Uri "$ApiUrl$r" -UseBasicParsing -TimeoutSec 10 | Out-Null; Write-Host "   200 $r" }
        catch { Write-Host "   $([int]$_.Exception.Response.StatusCode) $r (401 is fine: the route still JIT-compiled)" }
    }
}

Step 'Repo mirror' {
    if (-not $env:SENTINEL_REPO_MIRROR) { Write-Host '   SENTINEL_REPO_MIRROR not set; skipped'; return }
    git -C $env:SENTINEL_REPO_MIRROR remote update --prune
}

Write-Host ("Warm in {0:n0} s" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green
