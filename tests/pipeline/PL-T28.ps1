# PL-T28: production waits for a required reviewer (pending_deployments) until approved (deep-end S5).
# Default (PL-16): the real API on :8080 (fake verifier Passed). -OfflineFakeGate: the PL-12 WireMock fallback.
param([switch]$Approve, [switch]$OfflineFakeGate)
. "$PSScriptRoot/Common.ps1"
if ($OfflineFakeGate) { & (Join-Path $Root 'scripts/fake-gate.ps1') pass }
try {
    $before = Get-LatestRun 'payments-cd'
    gh workflow run payments-cd --repo $Repo --ref main
    $run = Wait-NewRun 'payments-cd' $before.databaseId
    $deadline = (Get-Date).AddMinutes(10)
    do {
        Start-Sleep 10
        $status = gh run view $run.databaseId --repo $Repo --json status --jq .status
        $pending = gh api "repos/$Repo/actions/runs/$($run.databaseId)/pending_deployments" | ConvertFrom-Json
    } until ($status -eq 'waiting' -or $status -eq 'completed' -or (Get-Date) -gt $deadline)
    $waiting = $status -eq 'waiting' -and @($pending | Where-Object { $_.environment.name -eq 'production' }).Count -eq 1
    if ($waiting -and $Approve) {
        $envId = gh api "repos/$Repo/environments/production" --jq .id
        gh api -X POST "repos/$Repo/actions/runs/$($run.databaseId)/pending_deployments" -F "environment_ids[]=$envId" -f state=approved -f comment="PL-T28" | Out-Null
    }
    Write-Result 'PL-T28' $waiting "run status=$status, pending production deployments=$(@($pending).Count)" $run.url
}
finally { if ($OfflineFakeGate) { & (Join-Path $Root 'scripts/fake-gate.ps1') down } }
