# PL-T29: dispatching payments-rollback with v1.4.1's tag puts production on 1.4.1 within 60 s of the deploy step.
param([Parameter(Mandatory)][string]$ImageTag, [string]$Environment = 'production')
. "$PSScriptRoot/Common.ps1"
$port = if ($Environment -eq 'production') { 5201 } else { 5101 }
$version = $ImageTag -replace '-[^-]+$', ''
$key = "pl-t29-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$before = Get-LatestRun 'payments-rollback'
gh workflow run payments-rollback --repo $Repo --ref main -f image_tag=$ImageTag -f environment=$Environment -f idempotency_key=$key -f incident_key=INC-1042
$run = Wait-NewRun 'payments-rollback' $before.databaseId
$sw = [Diagnostics.Stopwatch]::StartNew()
$reported = $null
while ($sw.Elapsed.TotalSeconds -lt 300) {
    try { $r = Invoke-RestMethod "http://localhost:$port/version" -TimeoutSec 3; $reported = if ($r -is [string]) { $r.Trim() } else { $r.version } } catch { }
    if ($reported -eq $version) { break }
    Start-Sleep 2
}
gh run watch $run.databaseId --repo $Repo *> $null
$deploy = (Get-Jobs $run.databaseId | Select-Object -First 1).steps | Where-Object name -eq 'Deploy'
$deploySeconds = if ($deploy.started_at -and $deploy.completed_at) { ([datetime]$deploy.completed_at - [datetime]$deploy.started_at).TotalSeconds } else { -1 }
Write-Result 'PL-T29' ($reported -eq $version -and $deploySeconds -ge 0 -and $deploySeconds -le 60) "version=$reported, deploy step ${deploySeconds}s" $run.url
