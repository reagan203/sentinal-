<#
.SYNOPSIS
  Runs deploy/smoke.sh (PL-13) through Git Bash or WSL, so Windows users get the same checks.
.EXAMPLE
  .\deploy\smoke.ps1 staging
#>
param([Parameter(Mandatory)][ValidateSet('staging', 'production')][string]$Environment)
$ErrorActionPreference = 'Stop'
# Prefer Git Bash: System32\bash.exe is the WSL launcher and fails when no distro is installed.
$candidates = @(
    (Join-Path $env:ProgramFiles 'Git\bin\bash.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Git\bin\bash.exe')
) + @((Get-Command bash -All -ErrorAction SilentlyContinue).Source)
$bash = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $bash) { throw 'bash not found: install Git for Windows or run inside WSL.' }
& $bash (Join-Path $PSScriptRoot 'smoke.sh') $Environment
exit $LASTEXITCODE
