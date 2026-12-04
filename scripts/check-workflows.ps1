<#
.SYNOPSIS
  Deep-end S6 guard (PL-13): fails if a pull_request workflow runs on the self-hosted runner without the
  same-repository guard. PowerShell twin of scripts/check-workflows.sh (which backend-ci runs).
#>
param([string]$Directory = (Join-Path (Split-Path -Parent $PSScriptRoot) '.github/workflows'))
$guard = 'github.event.pull_request.head.repo.full_name == github.repository'
$failed = $false
foreach ($wf in Get-ChildItem $Directory -Include *.yml, *.yaml -File -Recurse) {
    $lines = Get-Content $wf.FullName
    $isPr = $lines | Where-Object { $_ -match '^\s*(on:.*pull_request|pull_request(_target)?:|-\s*pull_request(_target)?\s*$)' }
    if (-not $isPr) { continue }
    $hosted = @($lines | Where-Object { $_ -match '^\s*runs-on:.*self-hosted' }).Count
    if ($hosted -eq 0) { continue }
    $guards = @($lines | Where-Object { $_.Contains($guard) }).Count
    if ($guards -lt $hosted) {
        Write-Host "ERROR $($wf.Name): $hosted self-hosted job(s) in a pull_request workflow but only $guards guard(s) (deep-end S6)" -ForegroundColor Red
        $failed = $true
    }
}
if ($failed) { exit 1 }
Write-Host 'check-workflows: OK (no unguarded self-hosted pull_request jobs)'
