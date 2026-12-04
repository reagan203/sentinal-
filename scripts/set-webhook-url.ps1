# Points the GitHub App's webhook at a new URL (PL-15), e.g. after starting a cloudflared quick tunnel:
#   cloudflared tunnel --url http://localhost:8080
#   .\scripts\set-webhook-url.ps1 https://<random>.trycloudflare.com
# Appends /api/v1/webhooks/github when the URL has no path. Needs SENTINEL_GITHUB_APP_ID and
# SENTINEL_GITHUB_PRIVATE_KEY_PATH in the environment (the same values as in .env). -DryRun prints the request only.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Url,
    [switch]$DryRun
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$uri = [Uri]$Url
if ($uri.AbsolutePath -eq "/") { $Url = $Url.TrimEnd('/') + "/api/v1/webhooks/github" }
$toolArgs = @($Url)
if ($DryRun) { $toolArgs += "--dry-run" }
dotnet run (Join-Path $root "scripts\tools\SetWebhookUrl.cs") -- @toolArgs
exit $LASTEXITCODE
