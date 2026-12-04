<#
.SYNOPSIS
  Prints per-job durations of the last N payments-cd runs (PL-19, NFR-P5 revised by deep-end S8: <= 4 min).
.DESCRIPTION
  "Pipeline" = first job start to last job end, minus the time production waited for its reviewer. Needs gh logged
  in with read access to the repo. Set SENTINEL_REPO to use another repo than reagan203/sentinal-.
.EXAMPLE
  .\scripts\measure-pipeline.ps1 -Last 3
#>
param(
    [int]$Last = 3,
    [string]$Workflow = 'payments-cd',
    [int]$BudgetSeconds = 240
)
$ErrorActionPreference = 'Stop'
$Repo = if ($env:SENTINEL_REPO) { $env:SENTINEL_REPO } else { 'reagan203/sentinal-' }

function Get-Seconds($from, $to) {
    if (-not $from -or -not $to) { return $null }
    [int]([DateTimeOffset]::Parse($to) - [DateTimeOffset]::Parse($from)).TotalSeconds
}

$runs = gh run list --repo $Repo --workflow $Workflow --status completed --limit $Last --json databaseId,url,conclusion,displayTitle | ConvertFrom-Json
if (-not $runs) { Write-Host "No completed $Workflow runs."; exit 1 }

$summary = foreach ($run in $runs) {
    $jobs = (gh api "repos/$Repo/actions/runs/$($run.databaseId)/jobs" | ConvertFrom-Json).jobs | Sort-Object started_at
    Write-Host ""
    Write-Host "$($run.displayTitle)  ($($run.conclusion))  $($run.url)"
    foreach ($job in $jobs) {
        '  {0,-24} {1,5} s' -f $job.name, (Get-Seconds $job.started_at $job.completed_at) | Write-Host
    }

    $first = ($jobs | Where-Object started_at | Select-Object -First 1).started_at
    $end = ($jobs | Where-Object completed_at | Sort-Object completed_at | Select-Object -Last 1).completed_at
    $total = Get-Seconds $first $end
    # Reviewer wait: the gap between the job before production ending and production starting.
    $prod = $jobs | Where-Object { $_.name -like 'production*' } | Select-Object -First 1
    $before = $jobs | Where-Object { $_.completed_at -and $prod -and $_.completed_at -le $prod.started_at } | Sort-Object completed_at | Select-Object -Last 1
    $wait = if ($prod -and $before) { [Math]::Max(0, (Get-Seconds $before.completed_at $prod.started_at)) } else { 0 }
    $net = if ($null -ne $total) { $total - $wait } else { $null }
    '  {0,-24} {1,5} s (wall {2} s, reviewer wait {3} s)' -f 'pipeline', $net, $total, $wait | Write-Host
    [pscustomobject]@{ Run = $run.databaseId; Seconds = $net; Pass = ($null -ne $net -and $net -le $BudgetSeconds -and $run.conclusion -eq 'success'); Url = $run.url }
}

Write-Host ""
$summary | Format-Table -AutoSize | Out-String | Write-Host
if (@($summary | Where-Object { -not $_.Pass }).Count -gt 0) {
    Write-Host "FAIL: at least one run failed or took longer than $BudgetSeconds s" -ForegroundColor Red
    exit 1
}
Write-Host "PASS: every run succeeded within $BudgetSeconds s" -ForegroundColor Green
