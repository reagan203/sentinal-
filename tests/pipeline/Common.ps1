# Shared helpers for the PL-T25..PL-T29 pipeline tests. They drive real GitHub, so they need gh logged in as a
# repo admin, the self-hosted runner online and (except PL-T25) the payments-cd workflow on main.
$ErrorActionPreference = 'Stop'
$Repo = if ($env:SENTINEL_REPO) { $env:SENTINEL_REPO } else { 'reagan203/sentinal-' }
$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Write-Result([string]$Id, [bool]$Pass, [string]$Detail, [string]$Url) {
    $color = if ($Pass) { 'Green' } else { 'Red' }
    Write-Host ("{0} {1}: {2}" -f ($(if ($Pass) { 'PASS' } else { 'FAIL' })), $Id, $Detail) -ForegroundColor $color
    if ($Url) { Write-Host "  run: $Url" }
    if (-not $Pass) { exit 1 }
}

function Get-LatestRun([string]$Workflow, [string]$Branch = 'main') {
    gh run list --repo $Repo --workflow $Workflow --branch $Branch --limit 1 --json databaseId,status,conclusion,url,headSha | ConvertFrom-Json | Select-Object -First 1
}

function Wait-NewRun([string]$Workflow, [string]$AfterId, [string]$Branch = 'main', [int]$Seconds = 120) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $run = Get-LatestRun $Workflow $Branch
        if ($run -and "$($run.databaseId)" -ne "$AfterId") { return $run }
        Start-Sleep 5
    }
    throw "No new $Workflow run on $Branch within $Seconds s"
}

function Get-Jobs([string]$RunId) {
    (gh api "repos/$Repo/actions/runs/$RunId/jobs" | ConvertFrom-Json).jobs
}
