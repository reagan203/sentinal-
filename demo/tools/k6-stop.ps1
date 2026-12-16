<#
.SYNOPSIS
  Stops the Sentinel demo load and nothing else (UI-14).
.DESCRIPTION
  Stops only k6 processes whose command line contains the absolute path of this folder's load.js
  (how k6-start.ps1 launches it). Other k6 runs are never touched. Exits 0 when nothing is running.
  Also removes the PID file written by k6-start.ps1 ($env:SENTINEL_K6_PID_FILE, default $env:TEMP\sentinel-demo-k6.pid).
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$loadJs = (Resolve-Path (Join-Path $PSScriptRoot 'load.js')).Path
$pidFile = $env:SENTINEL_K6_PID_FILE
if ([string]::IsNullOrWhiteSpace($pidFile)) { $pidFile = Join-Path $env:TEMP 'sentinel-demo-k6.pid' }

function Test-DemoK6([object]$Process) {
    return $null -ne $Process -and $Process.Name -ieq 'k6.exe' -and $Process.CommandLine -and
        $Process.CommandLine.Replace('/', '\').IndexOf($loadJs, [StringComparison]::OrdinalIgnoreCase) -ge 0
}

$targets = @(Get-CimInstance Win32_Process -Filter "Name='k6.exe'" | Where-Object { Test-DemoK6 $_ })

$stopped = 0
foreach ($target in $targets) {
    try {
        Stop-Process -Id $target.ProcessId -Force -ErrorAction Stop
        Write-Output "Stopped Sentinel demo load (k6 PID $($target.ProcessId))."
        $stopped++
    }
    catch [Microsoft.PowerShell.Commands.ProcessCommandException] {
        # Exited between the lookup and the stop.
    }
}

if (Test-Path $pidFile) { Remove-Item $pidFile -Force }

if ($stopped -eq 0) {
    Write-Output 'No Sentinel demo load is running.'
}
exit 0
