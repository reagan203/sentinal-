<#
.SYNOPSIS
  Sentinel deployment gate for local use (PL-12). Same behaviour as deploy/sentinel-gate.sh.
.EXAMPLE
  $env:SENTINEL_URL = 'http://localhost:8080'; $env:SENTINEL_TOKEN = '<pipeline token>'; .\deploy\sentinel-gate.ps1 dep-test
#>
param(
    [Parameter(Mandatory)][string]$DeploymentId,
    [int]$TimeoutSeconds = 300,
    [int]$PollSeconds = 5
)
$ErrorActionPreference = 'Stop'
if (-not $env:SENTINEL_URL) { throw 'SENTINEL_URL is required' }
if (-not $env:SENTINEL_TOKEN) { throw 'SENTINEL_TOKEN is required' }
$headers = @{ Authorization = "Bearer $($env:SENTINEL_TOKEN)" }
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ($true) {
    $v = Invoke-RestMethod -Uri "$($env:SENTINEL_URL)/api/v1/deployments/$DeploymentId/verification" -Headers $headers -TimeoutSec 10
    switch ($v.result) {
        'Passed' { Write-Host "gate: Passed ($($v.reason))"; exit 0 }
        { $_ -in 'Failed', 'Inconclusive' } {
            Write-Host "gate: $($v.result): $($v.reason)" -ForegroundColor Red
            Write-Host ("  baseline: error {0}  p95 {1} ms  pool {2}%" -f $v.baseline.errorRate, $v.baseline.p95Ms, $v.baseline.poolPct)
            Write-Host ("  post:     error {0}  p95 {1} ms  pool {2}%" -f $v.post.errorRate, $v.post.p95Ms, $v.post.poolPct)
            exit 1
        }
        'Pending' { }
        default { Write-Host "gate: unexpected result '$($v.result)'" -ForegroundColor Red; exit 1 }
    }
    if ((Get-Date) -gt $deadline) { Write-Host "gate: no verdict after $TimeoutSeconds s" -ForegroundColor Red; exit 1 }
    Write-Host "gate: Pending"
    Start-Sleep -Seconds $PollSeconds
}
