<#
.SYNOPSIS
  Starts the Sentinel demo load (load.js) in the background and records its PID (UI-14).
.DESCRIPTION
  Runs "k6 run <absolute path of load.js>" so k6-stop.ps1 can find exactly this process and nothing else.
  load.js reads BASE_URL, RPS, DURATION, SYNTHETIC and MODE from the environment. Extra arguments go to k6.

  PID file: $env:SENTINEL_K6_PID_FILE, default $env:TEMP\sentinel-demo-k6.pid
  Output:   the same path with .log (stdout) and .err.log (stderr)
  SENTINEL_K6_BIN overrides the k6 executable (default: k6 on PATH).
.EXAMPLE
  $env:BASE_URL = 'http://localhost:5201'; .\k6-start.ps1
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

if ([string]::IsNullOrWhiteSpace($env:BASE_URL)) {
    [Console]::Error.WriteLine('BASE_URL is required, e.g. http://localhost:5101 (staging) or http://localhost:5201 (production). Nothing was started.')
    exit 1
}

$loadJs = (Resolve-Path (Join-Path $PSScriptRoot 'load.js')).Path
$pidFile = $env:SENTINEL_K6_PID_FILE
if ([string]::IsNullOrWhiteSpace($pidFile)) { $pidFile = Join-Path $env:TEMP 'sentinel-demo-k6.pid' }
$logFile = [IO.Path]::ChangeExtension($pidFile, '.log')
$errFile = [IO.Path]::ChangeExtension($pidFile, '.err.log')

$k6 = $env:SENTINEL_K6_BIN
if ([string]::IsNullOrWhiteSpace($k6)) { $k6 = 'k6' }
$command = Get-Command $k6 -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $command) {
    [Console]::Error.WriteLine("k6 was not found ('$k6'). Install it (winget install k6 --source winget) or set SENTINEL_K6_BIN.")
    exit 1
}

if (Test-Path $pidFile) {
    $oldPid = 0
    if ([int]::TryParse((Get-Content $pidFile -Raw).Trim(), [ref]$oldPid)) {
        $old = Get-CimInstance Win32_Process -Filter "ProcessId=$oldPid" -ErrorAction SilentlyContinue
        if ($null -ne $old -and $old.Name -ieq 'k6.exe' -and $old.CommandLine -and
            $old.CommandLine.Replace('/', '\').IndexOf($loadJs, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            [Console]::Error.WriteLine("Sentinel demo load is already running (PID $oldPid). Stop it first with k6-stop.ps1.")
            exit 1
        }
    }
    Remove-Item $pidFile -Force
}

$arguments = @('run', "`"$loadJs`"") + @($args | ForEach-Object { "`"$_`"" })
$process = Start-Process -FilePath $command.Source -ArgumentList $arguments -WorkingDirectory (Get-Location).Path `
    -WindowStyle Hidden -RedirectStandardOutput $logFile -RedirectStandardError $errFile -PassThru

Set-Content -Path $pidFile -Value $process.Id -Encoding ascii
Write-Output "Started Sentinel demo load (PID $($process.Id)) against $($env:BASE_URL)."
Write-Output "Logs: $logFile and $errFile. Stop with .\k6-stop.ps1"
