# PL-T27: with the fake gate failing, verify-staging fails and production never starts.
# Needs the real API stopped; this starts .\scripts\fake-gate.ps1 fail and dispatches payments-cd.
. "$PSScriptRoot/Common.ps1"
& (Join-Path $Root 'scripts/fake-gate.ps1') fail
try {
    $before = Get-LatestRun 'payments-cd'
    gh workflow run payments-cd --repo $Repo --ref main
    $run = Wait-NewRun 'payments-cd' $before.databaseId
    gh run watch $run.databaseId --repo $Repo *> $null
    $jobs = Get-Jobs $run.databaseId
    $verify = ($jobs | Where-Object name -eq 'verify-staging').conclusion
    $prod = ($jobs | Where-Object name -eq 'production').conclusion
    Write-Result 'PL-T27' ($verify -eq 'failure' -and $prod -in @($null, 'skipped')) "verify-staging=$verify, production=$prod" $run.url
}
finally { & (Join-Path $Root 'scripts/fake-gate.ps1') down }
