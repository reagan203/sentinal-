# PL-T25: a PR that breaks a PaymentsApi regression test fails payments-ci and cannot be merged.
# Usage: .\tests\pipeline\PL-T25.ps1 -TestFile demo/PaymentsApi/tests/<RegressionTests>.cs
param([Parameter(Mandatory)][string]$TestFile)
. "$PSScriptRoot/Common.ps1"
$branch = "test/pl-t25-$([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())"
git -C $Root switch -c $branch | Out-Null
try {
    Add-Content (Join-Path $Root $TestFile) "`n// PL-T25: deliberately broken`npublic sealed class PlT25Broken { [Xunit.Fact] public void Fails() => Xunit.Assert.Fail(`"PL-T25`"); }"
    git -C $Root commit -am "PL-T25: break a regression test (do not merge)" | Out-Null
    git -C $Root push -u origin $branch | Out-Null
    $pr = gh pr create --repo $Repo --head $branch --base main --title "PL-T25 (do not merge)" --body "Pipeline test: payments-ci must fail."
    $run = Wait-NewRun 'payments-ci' '' $branch 180
    gh run watch $run.databaseId --repo $Repo --exit-status *> $null
    $run = Get-LatestRun 'payments-ci' $branch
    $state = gh pr view $pr --repo $Repo --json mergeStateStatus --jq .mergeStateStatus
    Write-Result 'PL-T25' ($run.conclusion -eq 'failure' -and $state -eq 'BLOCKED') "payments-ci=$($run.conclusion), mergeState=$state" $run.url
}
finally {
    gh pr close $branch --repo $Repo --delete-branch *> $null
    git -C $Root switch main | Out-Null
    git -C $Root branch -D $branch *> $null
}
