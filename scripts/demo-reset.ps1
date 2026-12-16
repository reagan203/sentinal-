<#
.SYNOPSIS
  Resets the demo to a clean, healthy state in under 90 s (PL-20, NFR-P8, deep-end R3). Twin of demo-reset.sh.
.DESCRIPTION
  main is never rewritten: each rehearsal moves forward (demo-ship-bug.ps1 ships the bug as a new PR, Sentinel's
  fix PR fixes it). The reset only restores runtime state:
    a) stop k6 and turn the bug toggle off (Dev 3's demo/tools scripts, when present)
    b) close open PRs labelled "sentinel" and delete their sentinel/fix-* branches; cancel running payments-cd runs
    c) Sentinel DB: TRUNCATE runtime tables (never a mass DELETE), keep users, catalog and deployment history, re-seed
    d) staging and production on the last production version that passed its gate, then smoke
    e) restart the worker and wait for the API
    f) (EXT) delete the old PaymentsApi series in Prometheus, so the Overview chart starts flat
    g) print a GREEN/RED readiness table
  Exit code 0 only when every required check is GREEN and the reset took less than -BudgetSeconds.
.EXAMPLE
  .\scripts\demo-reset.ps1
.EXAMPLE
  .\scripts\demo-reset.ps1 -SkipGitHub -Local      # Sentinel via dotnet run, no gh calls
#>
param(
    [string]$EnvFile = '.env',
    [switch]$SkipGitHub,
    [switch]$SkipDeploy,
    [switch]$Local,
    [int]$BudgetSeconds = 90
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib/repo.ps1')
$Repo = Get-SentinelRepo
$EnvPath = if ([IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $Root $EnvFile }
if (-not (Test-Path $EnvPath)) { throw "No $EnvPath. Run .\scripts\up-all.ps1 once first." }
foreach ($line in Get-Content $EnvPath) {
    if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
    $name, $value = $line -split '=', 2
    if (-not [Environment]::GetEnvironmentVariable($name.Trim(), 'Process')) { [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), 'Process') }
}
function Get-Port([string]$Name, [int]$Default) { $v = [Environment]::GetEnvironmentVariable($Name, 'Process'); if ($v) { $v } else { $Default } }
$ApiUrl = if ($env:SENTINEL_URL) { $env:SENTINEL_URL } else { "http://127.0.0.1:$(Get-Port SENTINEL_API_PORT 8080)" }
$WebUrl = "http://127.0.0.1:$(Get-Port SENTINEL_WEB_PORT 5173)"
$PrometheusUrl = "http://127.0.0.1:$(Get-Port PROMETHEUS_PORT 9090)"
$CollectorUrl = "http://127.0.0.1:$(Get-Port COLLECTOR_HEALTH_PORT 13133)"
$Payments = @(@{ Name = 'staging'; Port = (Get-Port PAYMENTS_STAGING_PORT 5101) }, @{ Name = 'production'; Port = (Get-Port PAYMENTS_PRODUCTION_PORT 5201) })
$Sentinel = @('compose', '-f', (Join-Path $Root 'deploy/compose.sentinel.yml'), '--env-file', $EnvPath)
$total = [Diagnostics.Stopwatch]::StartNew()
$timings = [ordered]@{}
$warnings = [Collections.Generic.List[string]]::new()

function Step([string]$Name, [scriptblock]$Block) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Write-Host "== $Name" -ForegroundColor Cyan
    try { & $Block } catch { $warnings.Add("$Name : $($_.Exception.Message)"); Write-Host "   WARN $($_.Exception.Message)" -ForegroundColor Yellow }
    $timings[$Name] = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
}

function Test-Http([string]$Url, [int]$Timeout = 3) {
    try { $r = Invoke-WebRequest -Uri $Url -TimeoutSec $Timeout -UseBasicParsing; return $r.StatusCode -lt 400 } catch { return $false }
}

$gh = [bool](Get-Command gh -ErrorAction SilentlyContinue) -and -not $SkipGitHub

# PL-02: the worker's readiness endpoint is not published; ask the app inside its container (no curl in the image).
function Test-WorkerReady {
    docker @Sentinel exec -T sentinel-worker dotnet Sentinel.Worker.dll healthcheck http://localhost:8081/health/ready 2>$null | Out-Null
    return $LASTEXITCODE -eq 0
}

Step 'a) load off, bug toggle off' {
    $tools = Join-Path $Root 'demo/tools'
    & (Join-Path $tools 'k6-stop.ps1')
    # Stops new leaks at once; step d then recreates the containers, which gives them a fresh pool.
    if ($env:PAYMENTS_ADMIN_TOKEN) {
        $previous = $env:BASE_URL
        foreach ($p in $Payments) {
            $env:BASE_URL = "http://127.0.0.1:$($p.Port)"
            & (Join-Path $tools 'bug-toggle.ps1') off
            if ($LASTEXITCODE -ne 0) { Write-Host "   no leak toggle on $($p.Name); step d recreates it" }
        }
        $env:BASE_URL = $previous
    } else { Write-Host '   PAYMENTS_ADMIN_TOKEN not set; step d turns the leak off by recreating the containers' }
    Get-Process k6 -ErrorAction SilentlyContinue | Stop-Process -Force
    $env:PAYMENTS_LEAK_CONNECTIONS = 'false'
}

Step 'b) close Sentinel PRs, cancel cd runs' {
    if (-not $gh) { Write-Host '   skipped (gh not available or -SkipGitHub)'; return }
    $prs = gh pr list --repo $Repo --label sentinel --state open --json number,headRefName | ConvertFrom-Json
    foreach ($pr in $prs) {
        if ($pr.headRefName -notlike 'sentinel/fix-*') { continue }
        gh pr close $pr.number --repo $Repo --delete-branch --comment 'Closed by demo-reset (PL-20).' | Out-Null
        Write-Host "   closed #$($pr.number) ($($pr.headRefName))"
    }
    foreach ($status in 'in_progress', 'queued', 'waiting') {
        $runs = gh run list --repo $Repo --workflow payments-cd --status $status --json databaseId | ConvertFrom-Json
        foreach ($run in $runs) { gh run cancel $run.databaseId --repo $Repo | Out-Null; Write-Host "   cancelled cd run $($run.databaseId)" }
    }
}

$production = $null
Step 'c) truncate runtime tables, re-seed' {
    $output = if ($Local) {
        $env:DOTNET_ENVIRONMENT = 'Development'
        dotnet run --project (Join-Path $Root 'src/Sentinel.Api') --no-launch-profile -- demo-reset 2>&1
    } else {
        docker @Sentinel run --rm --no-deps sentinel-api demo-reset 2>&1
    }
    if ($LASTEXITCODE -ne 0) { throw "demo-reset failed: $($output | Select-Object -Last 5 | Out-String)" }
    $line = $output | Where-Object { "$_" -like 'DEMO-RESET *' } | Select-Object -Last 1
    if (-not $line) { throw 'demo-reset printed no DEMO-RESET line' }
    $script:production = ("$line".Substring('DEMO-RESET '.Length)) | ConvertFrom-Json
    Write-Host "   truncated $($production.truncated) tables; last verified production: $($production.productionVersion) ($($production.productionImageTag))"
}

Step 'd) staging and production on the last good version' {
    if ($SkipDeploy) { Write-Host '   skipped (-SkipDeploy)'; return }
    $tag = $null; $version = $null
    if ($production -and $production.productionImageTag) {
        $tag = ($production.productionImageTag -split ':')[-1]; $version = $production.productionVersion
    } elseif ($env:PAYMENTS_GOOD_TAG) {
        $tag = $env:PAYMENTS_GOOD_TAG; $version = $env:PAYMENTS_GOOD_VERSION
        Write-Host "   no verified production deployment yet; using PAYMENTS_GOOD_TAG $tag"
    } else { throw 'No verified production deployment and no PAYMENTS_GOOD_TAG in .env' }
    foreach ($envName in 'staging', 'production') {
        & (Join-Path $Root 'deploy/deploy.ps1') $envName $tag $version -Pull missing -Recreate
        & (Join-Path $Root 'deploy/smoke.ps1') $envName
    }
}

Step 'e) restart worker, wait for API and worker' {
    if (-not $Local) { docker @Sentinel restart sentinel-worker | Out-Null }
    $deadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Http "$ApiUrl/health/ready")) {
        if ((Get-Date) -gt $deadline) { throw "API not ready at $ApiUrl/health/ready after 30 s" }
        Start-Sleep -Milliseconds 500
    }
    # PL-02: the worker is ready when Postgres answers and its job loop ticks (probed inside the container).
    if (-not $Local) {
        while (-not (Test-WorkerReady)) {
            if ((Get-Date) -gt $deadline) { throw 'worker not ready (/health/ready on :8081) after 30 s' }
            Start-Sleep -Milliseconds 500
        }
    }
}

Step 'f) flatten Prometheus (EXT)' {
    try {
        Invoke-WebRequest -Method Post -UseBasicParsing -TimeoutSec 5 -Uri ($PrometheusUrl + '/api/v1/admin/tsdb/delete_series?match[]={service_name="payments-api"}') | Out-Null
        Invoke-WebRequest -Method Post -UseBasicParsing -TimeoutSec 10 -Uri "$PrometheusUrl/api/v1/admin/tsdb/clean_tombstones" | Out-Null
    } catch { Write-Host '   admin API not enabled or Prometheus down; chart keeps the old series' }
}

$elapsed = [Math]::Round($total.Elapsed.TotalSeconds, 1)

# g) readiness
$checks = [Collections.Generic.List[object]]::new()
function Check([string]$Name, [bool]$Ok, [string]$Detail = '', [switch]$Optional) {
    $checks.Add([pscustomobject]@{ Check = $Name; State = $(if ($Ok) { 'GREEN' } elseif ($Optional) { 'AMBER' } else { 'RED' }); Detail = $Detail })
}
Check 'API' (Test-Http "$ApiUrl/health/ready") "$ApiUrl/health/ready"
$worker = if ($Local) { $true } else { Test-WorkerReady }
Check 'Worker' $worker $(if ($Local) { 'dotnet run (not checked)' } else { '/health/ready: postgres, job loop' })
Check 'Web' (Test-Http $WebUrl) $WebUrl -Optional
$targets = try { (Invoke-RestMethod "$PrometheusUrl/api/v1/targets?state=active" -TimeoutSec 3).data.activeTargets } catch { @() }
$down = @($targets | Where-Object { $_.health -ne 'up' })
Check 'Prometheus targets' ($targets.Count -gt 0 -and $down.Count -eq 0) "$($targets.Count) active, $($down.Count) down"
Check 'Collector' (Test-Http $CollectorUrl) $CollectorUrl
foreach ($e in $Payments) {
    $v = try { $r = Invoke-RestMethod "http://127.0.0.1:$($e.Port)/version" -TimeoutSec 3; if ($r -is [string]) { $r.Trim() } else { $r.version } } catch { $null }
    $expected = if ($production) { $production.productionVersion } else { $env:PAYMENTS_GOOD_VERSION }
    Check $e.Name ($v -and (-not $expected -or $v -eq $expected)) "version $v (expected $expected)"
}
if ($gh) {
    $runners = try { (gh api "repos/$Repo/actions/runners" | ConvertFrom-Json).runners } catch { @() }
    $online = @($runners | Where-Object { $_.status -eq 'online' -and ($_.labels.name -contains 'sentinel-demo' -or $_.labels.name -contains 'sentinel-demo-failover') })
    Check 'Runner online' ($online.Count -gt 0) (($online | ForEach-Object name) -join ', ')
} else { Check 'Runner online' $false 'not checked (-SkipGitHub)' -Optional }
$keyPath = if ($env:GITHUB_APP_KEY_FILE) { $env:GITHUB_APP_KEY_FILE } else { $env:SENTINEL_GITHUB_PRIVATE_KEY_PATH }
Check 'GitHub App' ([bool]$env:SENTINEL_GITHUB_APP_ID -and [bool]$keyPath -and (Test-Path ($keyPath + ''))) 'app id + key file present (token minted by the worker)' -Optional
Check 'Webhook path' $true $(if ($env:SENTINEL_WEBHOOK_TUNNEL) { "tunnel $($env:SENTINEL_WEBHOOK_TUNNEL) + polling" } else { 'polling fallback (5 s)' })
if ($env:LLM_HEALTH_URL) { Check 'LLM provider' (Test-Http $env:LLM_HEALTH_URL 5) $env:LLM_HEALTH_URL }
else { Check 'LLM provider' $false 'set LLM_HEALTH_URL to Dev 2''s health endpoint' -Optional }
$ErrorActionPreference = 'Continue'
docker image inspect sentinel-sandbox-payments:current *> $null
$ErrorActionPreference = 'Stop'
Check 'Sandbox image' ($LASTEXITCODE -eq 0) 'sentinel-sandbox-payments:current' -Optional

Write-Host ''
$timings.GetEnumerator() | ForEach-Object { '{0,-48} {1,6} s' -f $_.Key, $_.Value } | Write-Host
Write-Host ('{0,-48} {1,6} s (budget {2} s)' -f 'TOTAL', $elapsed, $BudgetSeconds)
Write-Host ''
foreach ($c in $checks) {
    $color = @{ GREEN = 'Green'; AMBER = 'Yellow'; RED = 'Red' }[$c.State]
    Write-Host ('{0,-20} {1,-6} {2}' -f $c.Check, $c.State, $c.Detail) -ForegroundColor $color
}
foreach ($w in $warnings) { Write-Host "WARN $w" -ForegroundColor Yellow }

$red = @($checks | Where-Object State -eq 'RED')
if ($red.Count -gt 0 -or $elapsed -gt $BudgetSeconds -or $warnings.Count -gt 0) {
    Write-Host "NOT READY ($($red.Count) red, $($warnings.Count) step warnings, $elapsed s)" -ForegroundColor Red
    exit 1
}
Write-Host "READY in $elapsed s" -ForegroundColor Green
