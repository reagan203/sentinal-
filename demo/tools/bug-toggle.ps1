<#
.SYNOPSIS
  Turns the PaymentsApi planted connection leak on or off (UI-14).
.DESCRIPTION
  Calls PUT {BASE_URL}/admin/leak with X-Admin-Token and {"enabled":..,"rate":..}, then checks the
  returned settings before reporting success. The token is never printed.

  Environment:
    BASE_URL              PaymentsApi base URL, required (no default)
    PAYMENTS_ADMIN_TOKEN  required; must match the token PaymentsApi was started with
    PAYMENTS_LEAK_RATE    fraction of requests that leak when on, 0..1 (default 0.05)

  Exit codes: 0 success, 1 usage or configuration, 2 HTTP or connection failure, 3 verification mismatch.

  Turning the leak off stops new leaks only. Connections already leaked stay checked out until PaymentsApi restarts.
.EXAMPLE
  $env:PAYMENTS_ADMIN_TOKEN = '<token>'; .\bug-toggle.ps1 on
#>
param([Parameter(Position = 0)][string]$State)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

function Write-Usage {
    [Console]::Error.WriteLine('Usage: bug-toggle.ps1 on|off')
}

if ($State -ne 'on' -and $State -ne 'off') {
    Write-Usage
    exit 1
}
$enabled = $State -eq 'on'

$baseUrl = $env:BASE_URL
if ([string]::IsNullOrWhiteSpace($baseUrl)) {
    [Console]::Error.WriteLine('BASE_URL is required, e.g. http://localhost:5101 (staging) or http://localhost:5201 (production). No request was sent.')
    exit 1
}
$baseUrl = $baseUrl.Trim().TrimEnd('/')
if ($baseUrl -notmatch '^https?://[^\s/]+') {
    [Console]::Error.WriteLine("BASE_URL must be an http(s) URL (got '$baseUrl').")
    exit 1
}

$rateText = $env:PAYMENTS_LEAK_RATE
if ([string]::IsNullOrWhiteSpace($rateText)) { $rateText = '0.05' }
$rate = 0.0
$parsed = [double]::TryParse($rateText.Trim(), [Globalization.NumberStyles]::Float,
    [Globalization.CultureInfo]::InvariantCulture, [ref]$rate)
if (-not $parsed -or $rate -lt 0 -or $rate -gt 1) {
    [Console]::Error.WriteLine("PAYMENTS_LEAK_RATE must be a number from 0 to 1 (got '$rateText').")
    exit 1
}

$token = $env:PAYMENTS_ADMIN_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    [Console]::Error.WriteLine('PAYMENTS_ADMIN_TOKEN is not set. Set it to the token PaymentsApi was started with; no request was sent.')
    exit 1
}

$url = "$baseUrl/admin/leak"
$rateJson = $rate.ToString('R', [Globalization.CultureInfo]::InvariantCulture)
$body = '{"enabled":' + $enabled.ToString().ToLowerInvariant() + ',"rate":' + $rateJson + '}'

$status = 0
$content = ''
try {
    $response = Invoke-WebRequest -Uri $url -Method Put -UseBasicParsing -TimeoutSec 10 `
        -ContentType 'application/json' -Headers @{ 'X-Admin-Token' = $token } -Body $body
    $status = [int]$response.StatusCode
    $content = [string]$response.Content
}
catch [System.Net.WebException] {
    $webResponse = $_.Exception.Response
    if ($null -eq $webResponse) {
        [Console]::Error.WriteLine("Could not reach PaymentsApi at $baseUrl ($($_.Exception.Status)). Is it running?")
        exit 2
    }
    $status = [int]$webResponse.StatusCode
}
finally {
    $token = $null
}

switch ($status) {
    200 { }
    401 {
        [Console]::Error.WriteLine('PaymentsApi rejected the admin token (401). Check PAYMENTS_ADMIN_TOKEN matches the running app.')
        exit 2
    }
    404 {
        [Console]::Error.WriteLine("PaymentsApi returned 404 for $url. The app has no PAYMENTS_ADMIN_TOKEN configured (admin endpoints are off), or BASE_URL points at the wrong service. The leak was NOT changed.")
        exit 2
    }
    400 {
        [Console]::Error.WriteLine('PaymentsApi rejected the request (400): the leak rate must be from 0 to 1.')
        exit 2
    }
    default {
        [Console]::Error.WriteLine("Unexpected response from PaymentsApi: HTTP $status. The leak state is unknown.")
        exit 2
    }
}

try {
    $result = $content | ConvertFrom-Json
}
catch {
    [Console]::Error.WriteLine('PaymentsApi returned 200 but the body was not JSON. The leak state is unknown.')
    exit 3
}

$names = @($result.PSObject.Properties.Name)
if (-not ($names -contains 'enabled' -and $names -contains 'rate') -or
    [bool]$result.enabled -ne $enabled -or [math]::Abs([double]$result.rate - $rate) -gt 1e-9) {
    [Console]::Error.WriteLine("PaymentsApi answered 200 but reported a different setting: $content")
    exit 3
}

if ($enabled) {
    Write-Output "Leak ON at $baseUrl (rate $rateJson): about $([math]::Round($rate * 100, 2))% of payments now leak a connection."
}
else {
    Write-Output "Leak OFF at $baseUrl. New payments no longer leak, but connections already leaked stay checked out until PaymentsApi restarts."
}
exit 0
