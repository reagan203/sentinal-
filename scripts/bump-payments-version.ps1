<#
.SYNOPSIS
  Bumps demo/PaymentsApi/version.txt (PL-12): 1.4.2 -> 1.4.3 by default, or -Part minor / major.
.EXAMPLE
  .\scripts\bump-payments-version.ps1
#>
param([ValidateSet('patch', 'minor', 'major')][string]$Part = 'patch')
$ErrorActionPreference = 'Stop'
$file = Join-Path (Split-Path -Parent $PSScriptRoot) 'demo/PaymentsApi/version.txt'
if (-not (Test-Path $file)) { throw "$file not found (Dev 3 creates it with PaymentsApi)." }
$current = (Get-Content $file -Raw).Trim()
if ($current -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "version.txt holds '$current', expected MAJOR.MINOR.PATCH" }
[int]$ma = $Matches[1]; [int]$mi = $Matches[2]; [int]$pa = $Matches[3]
switch ($Part) { 'major' { $ma++; $mi = 0; $pa = 0 } 'minor' { $mi++; $pa = 0 } 'patch' { $pa++ } }
$next = "$ma.$mi.$pa"
[IO.File]::WriteAllText($file, "$next`n")
Write-Host "PaymentsApi $current -> $next"
