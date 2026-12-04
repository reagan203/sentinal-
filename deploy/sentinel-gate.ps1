<#
.SYNOPSIS
  Sentinel deployment gate for local use (PL-12, PL-16). Same behaviour as deploy/sentinel-gate.sh: Passed -> exit 0;
  Failed, Inconclusive, a failed request or no verdict before the timeout -> exit 1.
  Defaults come from GATE_TIMEOUT_SECONDS (300) and GATE_POLL_SECONDS (5), like the bash script.
.EXAMPLE
  $env:SENTINEL_URL = 'http://localhost:8080'; $env:SENTINEL_TOKEN = '<pipeline token>'; .\deploy\sentinel-gate.ps1 dep-test
#>
param(
    [Parameter(Mandatory)][string]$DeploymentId,
    [int]$TimeoutSeconds = $(if ($env:GATE_TIMEOUT_SECONDS) { [int]$env:GATE_TIMEOUT_SECONDS } else { 300 }),
    [int]$PollSeconds = $(if ($env:GATE_POLL_SECONDS) { [int]$env:GATE_POLL_SECONDS } else { 5 })
)
$ErrorActionPreference = 'Stop'
if (-not $env:SENTINEL_URL) { throw 'SENTINEL_URL is required' }
if (-not $env:SENTINEL_TOKEN) { throw 'SENTINEL_TOKEN is required' }
$headers = @{ Authorization = "Bearer $($env:SENTINEL_TOKEN)" }
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ($true) {
    try {
        $v = Invoke-RestMethod -Uri "$($env:SENTINEL_URL)/api/v1/deployments/$DeploymentId/verification" -Headers $headers -TimeoutSec 10
    } catch {
        Write-Host "gate: request failed: $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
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
    Write-Host "gate: Pending ($([int]($deadline - (Get-Date)).TotalSeconds)s left)"
    Start-Sleep -Seconds $PollSeconds
}
