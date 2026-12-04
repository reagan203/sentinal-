# PL-T42 (Performance, manual): three consecutive payments-cd runs, each staging + gate + production <= 4 min
# (NFR-P5 as revised by deep-end S8). Each cycle bumps demo/PaymentsApi/version.txt on a branch, opens a PR, merges
# it with squash once payments-ci passes, approves production through gh api as soon as the pending deployment
# appears, then measures the run. Needs: gh as a repo admin, the runner online, the Sentinel API on :8080 (gate).
# This pushes branches and merges PRs on the real repo: run it only when you mean to.
param([int]$Cycles = 3, [int]$BudgetSeconds = 240)
. "$PSScriptRoot/Common.ps1"

$results = @()
for ($i = 1; $i -le $Cycles; $i++) {
    Push-Location $Root
    try {
        git fetch origin main --quiet
        $branch = "perf/pl-t42-$(Get-Date -Format yyyyMMddHHmmss)"
        git switch --create $branch origin/main --quiet
        & (Join-Path $Root 'scripts/bump-payments-version.ps1')
        $version = (Get-Content (Join-Path $Root 'demo/PaymentsApi/version.txt') -Raw).Trim()
        git add demo/PaymentsApi/version.txt
        git commit --quiet -m "PL-T42: bump PaymentsApi to $version"
        git push --quiet -u origin $branch
        $before = Get-LatestRun 'payments-cd'
        gh pr create --repo $Repo --base main --head $branch --title "PL-T42: bump PaymentsApi to $version" --body "Pipeline speed run $i of $Cycles (PL-T42)." | Out-Null
        gh pr checks $branch --repo $Repo --watch --fail-fast | Out-Null
        gh pr merge $branch --repo $Repo --squash --delete-branch | Out-Null
    }
    finally {
        git switch --quiet - 2>$null
        Pop-Location
    }

    $run = Wait-NewRun 'payments-cd' $before.databaseId 'main' 180
    $envId = gh api "repos/$Repo/environments/production" --jq .id
    $deadline = (Get-Date).AddMinutes(10)
    $approved = $false
    do {
        Start-Sleep 3
        $status = gh run view $run.databaseId --repo $Repo --json status --jq .status
        if (-not $approved -and $status -eq 'waiting') {
            gh api -X POST "repos/$Repo/actions/runs/$($run.databaseId)/pending_deployments" -F "environment_ids[]=$envId" -f state=approved -f comment="PL-T42 auto-approve" | Out-Null
            $approved = $true
        }
    } until ($status -eq 'completed' -or (Get-Date) -gt $deadline)

    $view = gh run view $run.databaseId --repo $Repo --json conclusion,url,jobs | ConvertFrom-Json
    $jobs = $view.jobs | Where-Object startedAt | Sort-Object startedAt
    $seconds = [int]([DateTimeOffset]::Parse(($jobs | Sort-Object completedAt | Select-Object -Last 1).completedAt) - [DateTimeOffset]::Parse($jobs[0].startedAt)).TotalSeconds
    $results += [pscustomobject]@{ Cycle = $i; Version = $version; Seconds = $seconds; Conclusion = $view.conclusion; Url = $view.url }
}

$results | Format-Table -AutoSize | Out-String | Write-Host
$failed = @($results | Where-Object { $_.Conclusion -ne 'success' -or $_.Seconds -gt $BudgetSeconds })
Write-Result 'PL-T42' ($failed.Count -eq 0) "$Cycles runs, budget $BudgetSeconds s (wall clock includes the auto-approval, a few seconds); details: .\scripts\measure-pipeline.ps1 -Last $Cycles" ''
