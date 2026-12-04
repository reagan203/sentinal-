<#
.SYNOPSIS
  PL-10 crash test: a job survives its worker being killed (Stop-Process -Force, the Windows "kill -9").
.DESCRIPTION
  1. Builds and starts the worker (Development, 10 s lease, 3 s heartbeat so the demo is quick).
  2. Enqueues a 15 s "dev.sleep" job through the API dev endpoint (POST /api/v1/dev/jobs).
  3. Waits until the job is Running, then kills the worker without any cleanup.
  4. Starts a second worker, which claims the job once the lease expires (database clock) and finishes it.
  The job row is printed after each step: watch LeaseOwner change and FencingToken go 1 -> 2.
  Needs: the dev stack up (.\scripts\dev.ps1 up) and the API running in Development (.\scripts\dev.ps1 api).
.EXAMPLE
  .\scripts\kill-worker-test.ps1
.EXAMPLE
  .\scripts\kill-worker-test.ps1 -ApiUrl http://localhost:8080 -EnvFile .env.example
#>
param(
    [string]$ApiUrl = 'http://localhost:8080',
    [string]$EnvFile = '.env',
    [int]$SleepSeconds = 15
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$EnvPath = if ([IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $Root $EnvFile }
if (-not (Test-Path $EnvPath)) { throw "No $EnvPath. Copy .env.example to .env (or pass -EnvFile .env.example)." }
$Compose = @('compose', '-f', (Join-Path $Root 'docker-compose.dev.yml'), '--env-file', $EnvPath)

# Same variables dev.ps1 loads, so the worker uses the dev database (POSTGRES_PORT etc.).
foreach ($line in Get-Content $EnvPath) {
    if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
    $name, $value = $line -split '=', 2
    if (-not [Environment]::GetEnvironmentVariable($name.Trim(), 'Process')) {
        [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), 'Process')
    }
}
if (-not $env:ConnectionStrings__Sentinel) {
    $port = if ($env:POSTGRES_PORT) { $env:POSTGRES_PORT } else { '5432' }
    $user = if ($env:POSTGRES_USER) { $env:POSTGRES_USER } else { 'sentinel' }
    $env:ConnectionStrings__Sentinel = "Host=127.0.0.1;Port=$port;Database=sentinel;Username=$user;Password=$($env:POSTGRES_PASSWORD)"
}

function Get-Job([string]$Id) {
    $sql = "select ""Status"", coalesce(""LeaseOwner"", '-'), ""FencingToken"", ""Attempts"" from ""Jobs"" where ""Id"" = '$Id'"
    # SQL goes in on stdin: Windows PowerShell drops the double quotes of quoted identifiers in native arguments.
    $row = $sql | docker @Compose exec -T postgres psql -U sentinel -d sentinel -tA -F '|' 
    $status, $owner, $token, $attempts = ($row | Select-Object -First 1) -split '\|'
    [pscustomobject]@{ Status = $status; LeaseOwner = $owner; FencingToken = $token; Attempts = $attempts }
}

function Wait-Job([string]$Id, [string]$Status, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $job = Get-Job $Id
        if ($job.Status -eq $Status) { return $job }
        Start-Sleep -Milliseconds 500
    }
    throw "Job $Id did not reach $Status within $Seconds s (last: $($job.Status))."
}

function Start-Worker([string]$Name, [string]$Dll) {
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:Sentinel__Jobs__WorkerId = $Name
    $env:Sentinel__Jobs__LeaseDuration = '00:00:10'
    $env:Sentinel__Jobs__HeartbeatInterval = '00:00:03'
    $log = Join-Path ([IO.Path]::GetTempPath()) "sentinel-$Name.log"
    $p = Start-Process -FilePath 'dotnet' -ArgumentList "`"$Dll`"" -WorkingDirectory (Split-Path $Dll) -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    Write-Host "Started $Name (pid $($p.Id)); log: $log"
    return $p
}

try { $null = Invoke-WebRequest -Uri "$ApiUrl/health" -UseBasicParsing -TimeoutSec 3 }
catch { throw "The API is not reachable at $ApiUrl. Start it in Development first: .\scripts\dev.ps1 api" }

Write-Host '== Building the worker'
dotnet build (Join-Path $Root 'src/Sentinel.Worker') -c Debug -nologo -v quiet | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Worker build failed.' }
$dll = Join-Path $Root 'src/Sentinel.Worker/bin/Debug/net10.0/Sentinel.Worker.dll'

$first = Start-Worker 'worker-1' $dll
$second = $null
try {
    Write-Host "== Enqueuing a $SleepSeconds s dev.sleep job"
    $body = @{ kind = 'dev.sleep'; payload = @{ seconds = $SleepSeconds } } | ConvertTo-Json -Compress
    $job = Invoke-RestMethod -Method Post -Uri "$ApiUrl/api/v1/dev/jobs" -Body $body -ContentType 'application/json'
    $id = $job.id
    Write-Host "Job $id"

    $running = Wait-Job $id 'Running' 60
    Write-Host '== Running on the first worker:'; $running | Format-Table | Out-String | Write-Host

    Write-Host "== Killing worker-1 (Stop-Process -Force, no shutdown, no lease release)"
    Stop-Process -Id $first.Id -Force
    $killedAt = Get-Date
    Get-Job $id | Format-Table | Out-String | Write-Host

    $second = Start-Worker 'worker-2' $dll
    $done = Wait-Job $id 'Done' ($SleepSeconds + 60)
    Write-Host ("== Done {0:n0} s after the kill:" -f ((Get-Date) - $killedAt).TotalSeconds)
    $done | Format-Table | Out-String | Write-Host

    if ($done.LeaseOwner -ne 'worker-2' -or [int]$done.FencingToken -lt 2) { throw 'Unexpected final state: the job should be finished by worker-2 with fencing token >= 2.' }
    Write-Host 'PASS: the job resumed on another worker after kill -9.' -ForegroundColor Green
}
finally {
    foreach ($p in @($first, $second)) {
        if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    }
}
