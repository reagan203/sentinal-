<#
.SYNOPSIS
  Prints fresh random values for every secret in .env.example (PL-19). Copy them into .env yourself.
.DESCRIPTION
  The API refuses to start in Demo or Production while any of these still has its .env.example value. This script
  only prints; it never reads or writes .env. Keep the output out of git and chat.
  After changing COLLECTOR_TOKEN or POSTGRES_PASSWORD, recreate the containers that use them
  (docker compose ... up -d --force-recreate). Postgres keeps its old password in an existing volume: either reset
  the volume (.\scripts\dev.ps1 reset) or run ALTER USER sentinel PASSWORD '...' first.
.EXAMPLE
  .\scripts\new-secrets.ps1
#>
$ErrorActionPreference = 'Stop'

function New-Secret([int]$Bytes) {
    $buffer = [byte[]]::new($Bytes)
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buffer)  # works on Windows PowerShell 5.1 too
    # URL-safe base64 without padding: safe in .env, connection strings and HTTP headers.
    [Convert]::ToBase64String($buffer).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$seedPassword = 'Sn-' + (New-Secret 12) + '!1'
@(
    "POSTGRES_PASSWORD=$(New-Secret 24)"
    "COLLECTOR_TOKEN=$(New-Secret 32)"
    "SENTINEL_JWT_KEY=$(New-Secret 48)"
    "SENTINEL_PIPELINE_TOKEN=$(New-Secret 32)"
    "SENTINEL_SEED_PASSWORD=$seedPassword"
    "SENTINEL_GITHUB_WEBHOOK_SECRET=$(New-Secret 32)"
    "PAYMENTS_ADMIN_TOKEN=$(New-Secret 24)"
) | Write-Output
Write-Host ''
Write-Host 'Paste these into .env. Also update: the GitHub App webhook secret (if you changed it) and the' -ForegroundColor Yellow
Write-Host 'SENTINEL_TOKEN environment secret in staging, production and production-rollback (= SENTINEL_PIPELINE_TOKEN).' -ForegroundColor Yellow
