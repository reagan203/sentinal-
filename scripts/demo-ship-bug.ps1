<#
.SYNOPSIS
  Ships the demo bug as a new, harmless-looking PR on top of main (PL-20, SRS 19).
.DESCRIPTION
  main is never rewritten. Each rehearsal moves forward: this script branches demo/ship-<timestamp> from main,
  brings back the leaking code in ProcessPaymentAsync when an earlier rehearsal's fix is in main (the reverse of
  fixtures/inc-1042/repo/expected-fix.diff), turns the leak on by default (demo/tools/bug.patch), bumps the
  PaymentsApi version, opens "Refactor payment persistence", waits for payments-ci, squash-merges it and prints the
  payments-cd run URL. Sentinel's fix PR later fixes it, so main ends healthy each time.
  This pushes a branch and merges a PR on the real repo.
.EXAMPLE
  .\scripts\demo-ship-bug.ps1
.EXAMPLE
  .\scripts\demo-ship-bug.ps1 -NoMerge     # open the PR only; merge it yourself on stage
#>
param(
    [string]$Patch = 'demo/tools/bug.patch',
    [string]$Fix = 'fixtures/inc-1042/repo/expected-fix.diff',
    [string]$Title = 'Refactor payment persistence',
    [switch]$NoMerge
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib/repo.ps1')
$Repo = Get-SentinelRepo
$patchPath = Join-Path $Root $Patch
if (-not (Test-Path $patchPath)) { throw "$Patch not found. It belongs in demo/tools and must apply cleanly on current main." }

Push-Location $Root
$startBranch = git branch --show-current
try {
    if (git status --porcelain) { throw 'Working tree has changes; commit or stash them first.' }
    git fetch origin main --quiet
    $branch = "demo/ship-$(Get-Date -Format yyyyMMdd-HHmmss)"
    git switch --quiet --create $branch origin/main
    # The last rehearsal's fix removed the leaking code and left the switch on; undo whichever of the two is there.
    git apply --quiet --reverse --check $Fix
    if ($LASTEXITCODE -eq 0) { git apply --reverse --index $Fix }
    git apply --quiet --reverse --check $patchPath
    if ($LASTEXITCODE -ne 0) {
        git apply --index $patchPath
        if ($LASTEXITCODE -ne 0) { throw "$Patch does not apply on origin/main" }
    }
    git apply --quiet --check $Fix
    if ($LASTEXITCODE -ne 0) { throw "ProcessPaymentAsync on origin/main no longer matches $Fix, so the bug cannot be reintroduced." }
    & (Join-Path $PSScriptRoot 'bump-payments-version.ps1')
    git add demo/PaymentsApi/version.txt
    $version = (Get-Content (Join-Path $Root 'demo/PaymentsApi/version.txt') -Raw).Trim()
    git commit --quiet -m "Refactor payment persistence ($version)"
    git push --quiet -u origin $branch

    $before = gh run list --repo $Repo --workflow payments-cd --branch main --limit 1 --json databaseId --jq '.[0].databaseId'
    $url = gh pr create --repo $Repo --base main --head $branch --title $Title `
        --body 'Moves the payment write into the repository and tidies connection handling.'
    Write-Host "PR: $url"
    if ($NoMerge) { return }

    gh pr checks $branch --repo $Repo --watch --fail-fast
    if ($LASTEXITCODE -ne 0) { throw 'payments-ci failed on the demo PR' }
    gh pr merge $branch --repo $Repo --squash --delete-branch
    if ($LASTEXITCODE -ne 0) { throw 'merge failed' }

    $deadline = (Get-Date).AddMinutes(2)
    do {
        Start-Sleep 3
        $run = gh run list --repo $Repo --workflow payments-cd --branch main --limit 1 --json databaseId,url | ConvertFrom-Json | Select-Object -First 1
    } until (($run -and "$($run.databaseId)" -ne "$before") -or (Get-Date) -gt $deadline)
    if ($run -and "$($run.databaseId)" -ne "$before") { Write-Host "payments-cd: $($run.url)" -ForegroundColor Green }
    else { Write-Host 'No new payments-cd run within 2 min; check the Actions tab.' -ForegroundColor Yellow }
}
finally {
    if ($startBranch) { git switch --quiet $startBranch 2>$null }
    Pop-Location
}
