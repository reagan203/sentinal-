# PL-T27: with the gate failing, verify-staging fails and production never starts.
# Default (PL-16): the real API on :8080 started with Sentinel__FakeVerifier__Result=Failed (docs/components/pipelines.md).
# -OfflineFakeGate: the PL-12 WireMock fallback instead; the real API must be stopped.
param([switch]$OfflineFakeGate)
. "$PSScriptRoot/Common.ps1"
if ($OfflineFakeGate) { & (Join-Path $Root 'scripts/fake-gate.ps1') fail }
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
finally { if ($OfflineFakeGate) { & (Join-Path $Root 'scripts/fake-gate.ps1') down } }
