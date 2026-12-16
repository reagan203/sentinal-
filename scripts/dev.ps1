<#
.SYNOPSIS
  Sentinel developer stack helper (J-06, PL-02 slice A).
.EXAMPLE
  .\scripts\dev.ps1 up; .\scripts\dev.ps1 wait; .\scripts\dev.ps1 migrate; .\scripts\dev.ps1 api
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('up', 'down', 'reset', 'logs', 'ps', 'wait', 'migrate', 'seed', 'api', 'worker', 'test', 'help')]
    [string]$Command = 'help',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Compose = @('compose', '-f', (Join-Path $Root 'docker-compose.dev.yml'), '--env-file', (Join-Path $Root '.env'))

function Import-DotEnv {
    $envFile = Join-Path $Root '.env'
    if (-not (Test-Path $envFile)) {
        Copy-Item (Join-Path $Root '.env.example') $envFile
        Write-Host 'Created .env from .env.example'
    }
    foreach ($line in Get-Content $envFile) {
        if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
        $name, $value = $line -split '=', 2
        [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), 'Process')
    }
    if ($env:SENTINEL_DB) { $env:ConnectionStrings__Sentinel = $env:SENTINEL_DB }
    if ($env:COLLECTOR_TOKEN) { $env:Sentinel__Ingest__CollectorToken = $env:COLLECTOR_TOKEN }
}

function Initialize-Network {
    docker network inspect sentinel-net *> $null
    if ($LASTEXITCODE -ne 0) { docker network create sentinel-net | Out-Null; Write-Host 'Created docker network sentinel-net' }
}

function Test-Url([string]$Url) {
    try { $null = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3; return $true } catch { return $false }
}

function Wait-Stack {
    $deadline = (Get-Date).AddSeconds(120)
    $checks = [ordered]@{
        'postgres'       = { (docker @Compose ps --format '{{.Service}} {{.Health}}' postgres) -match 'healthy' }
        'otel-collector' = { Test-Url "http://127.0.0.1:$(if ($env:COLLECTOR_HEALTH_PORT) { $env:COLLECTOR_HEALTH_PORT } else { 13133 })" }
        'prometheus'     = { Test-Url "http://127.0.0.1:$(if ($env:PROMETHEUS_PORT) { $env:PROMETHEUS_PORT } else { 9090 })/-/ready" }
    }
    foreach ($name in $checks.Keys) {
        while (-not (& $checks[$name])) {
            if ((Get-Date) -gt $deadline) { throw "Timed out waiting for $name (120 s)." }
            Start-Sleep -Seconds 2
        }
        Write-Host "$name healthy"
    }
}

Import-DotEnv
switch ($Command) {
    'up'      { Initialize-Network; docker @Compose up -d @Rest }
    'down'    { docker @Compose down @Rest }
    'reset'   { docker @Compose down -v; Initialize-Network; docker @Compose up -d }
    'logs'    { docker @Compose logs -f --tail 200 @Rest }
    'ps'      { docker @Compose ps }
    'wait'    { Wait-Stack }
    'migrate' { dotnet run --project (Join-Path $Root 'src/Sentinel.Api') -- migrate }
    'seed'    { dotnet run --project (Join-Path $Root 'src/Sentinel.Api') -- seed }
    'api'     { dotnet run --project (Join-Path $Root 'src/Sentinel.Api') @Rest }
    'worker'  { dotnet run --project (Join-Path $Root 'src/Sentinel.Worker') @Rest }
    'test'    { dotnet test (Join-Path $Root 'Sentinel.sln') @Rest }
    default   { Get-Help $PSCommandPath -Detailed }
}
