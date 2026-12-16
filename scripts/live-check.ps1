<#
.SYNOPSIS
  Checks the parts that only a real account can prove: a live AI model, the GitHub App and a real deployment.
.DESCRIPTION
  PowerShell twin of live-check.sh. Names what is missing, never prints a value. A check whose settings are missing is
  not run and the script ends with 1, so "passed" always means it really ran.
  Settings come from the environment, else from .env.
.EXAMPLE
  .\scripts\live-check.ps1           # what is ready and what is missing (changes nothing)
.EXAMPLE
  .\scripts\live-check.ps1 model     # replays INC-1042 against the live model (uses paid tokens)
.EXAMPLE
  .\scripts\live-check.ps1 github    # opens a real PR with the App, checks it, closes it and deletes its branch
.EXAMPLE
  .\scripts\live-check.ps1 deploy    # starts payments-cd on main; production still waits for your approval
#>
param(
    [ValidateSet('check', 'model', 'github', 'deploy')][string]$What = 'check',
    [string]$EnvFile = '.env',
    [ValidateRange(1, 50)][int]$ModelRuns = 3
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$EnvPath = if ([IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $Root $EnvFile }
$Workflow = 'payments-cd'
. (Join-Path $PSScriptRoot 'lib/repo.ps1')

# The environment wins over the file. Only the names asked for are looked at.
function Get-Setting([string]$Name) {
    $value = [Environment]::GetEnvironmentVariable($Name)
    if ($value -or -not (Test-Path $EnvPath)) { return "$value" }
    $line = Get-Content $EnvPath | Where-Object { $_ -match "^\s*$Name\s*=" } | Select-Object -Last 1
    if (-not $line) { return '' }
    $value = ($line -replace "^\s*$Name\s*=\s*", '' -replace '\s+#.*$', '').Trim()
    if ($value -match '^"(.*)"$' -or $value -match "^'(.*)'$") { $value = $Matches[1] }
    return $value
}

function Get-Vendor {
    $provider = Get-Setting 'SENTINEL_LLM_PROVIDER'
    if (-not $provider) { $provider = 'Gemini' }
    $prefix = @{ Gemini = 'GEMINI'; Anthropic = 'ANTHROPIC'; OpenAI = 'OPENAI' }[$provider]
    [pscustomobject]@{ Provider = $provider; Prefix = $prefix }
}

function Get-MissingForModel {
    $vendor = Get-Vendor
    if (-not $vendor.Prefix) { 'SENTINEL_LLM_PROVIDER must be Gemini, Anthropic or OpenAI' }
    elseif (-not (Get-Setting "$($vendor.Prefix)_API_KEY")) { "$($vendor.Prefix)_API_KEY" }
}

function Get-MissingForGitHub {
    if (-not (Get-Setting 'SENTINEL_GITHUB_REPOSITORY')) { 'SENTINEL_GITHUB_REPOSITORY' }
    if (Get-Setting 'SENTINEL_GITHUB_TOKEN') { return }
    foreach ($name in 'SENTINEL_GITHUB_APP_ID', 'SENTINEL_GITHUB_INSTALLATION_ID', 'SENTINEL_GITHUB_PRIVATE_KEY_PATH') {
        if (-not (Get-Setting $name)) { $name }
    }
    $key = Get-Setting 'SENTINEL_GITHUB_PRIVATE_KEY_PATH'
    if ($key -and -not (Test-Path $key)) { 'SENTINEL_GITHUB_PRIVATE_KEY_PATH names a file that does not exist' }
}

# gh writes to stderr when something is absent; that is an answer here, not a failure of the script.
function Invoke-Gh {
    $ErrorActionPreference = 'Continue'
    & gh @args 2>$null
}

function Get-MissingForDeploy {
    Invoke-Gh auth status | Out-Null
    if ($LASTEXITCODE -ne 0) { return 'gh auth login' }
    $repo = Get-SentinelRepo
    foreach ($environment in 'staging', 'production', 'production-rollback') {
        $names = @(Invoke-Gh secret list --env $environment --repo $repo --json name --jq '.[].name')
        if ($names -notcontains 'SENTINEL_TOKEN') { "secret SENTINEL_TOKEN in the GitHub environment '$environment'" }
    }
    $names = @(Invoke-Gh variable list --repo $repo --json name --jq '.[].name')
    foreach ($name in 'SENTINEL_URL', 'PAYMENTS_SERVICE_ID') { if ($names -notcontains $name) { "repository variable $name" } }
    $online = @(Invoke-Gh api "repos/$repo/actions/runners" --jq '.runners[].status') | Where-Object { $_ -eq 'online' }
    if (-not $online) { 'an online self-hosted runner' }
    $url = Invoke-Gh variable get SENTINEL_URL --repo $repo
    if ($url) {
        try { Invoke-WebRequest "$url/health/live" -UseBasicParsing -TimeoutSec 5 | Out-Null }
        catch { 'a running Sentinel API at the address in SENTINEL_URL' }
    }
}

function Write-Readiness([string]$Title, [string[]]$Missing) {
    if (-not $Missing) { Write-Host "READY    $Title" -ForegroundColor Green; return }
    Write-Host "MISSING  $Title" -ForegroundColor Yellow
    foreach ($item in $Missing) { Write-Host "           - $item" }
}

function Assert-Ready([string]$Title, [string[]]$Missing) {
    Write-Readiness $Title $Missing
    if ($Missing) { Write-Host 'Not run. Steps: docs/handover/manual-steps.md section 14.'; exit 1 }
}

# Sets the variables for the tests only, then puts the session back as it was.
function Invoke-LiveTest([hashtable]$Variables, [string[]]$Projects, [string]$Category) {
    $before = @{}
    foreach ($name in $Variables.Keys) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }
    try {
        foreach ($name in $Variables.Keys) { [Environment]::SetEnvironmentVariable($name, $Variables[$name]) }
        foreach ($project in $Projects) {
            dotnet test --project (Join-Path $Root "tests/$project") --filter-trait "Category=$Category"
            if ($LASTEXITCODE -ne 0) { return }
        }
    }
    finally {
        foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    }
}

switch ($What) {
    'check' {
        $model = @(Get-MissingForModel); $github = @(Get-MissingForGitHub); $deploy = @(Get-MissingForDeploy)
        Write-Readiness 'AI model' $model
        Write-Readiness 'GitHub App' $github
        Write-Readiness 'Deployment' $deploy
        if ($model.Count + $github.Count + $deploy.Count -gt 0) { exit 1 }
        exit 0
    }
    'model' {
        Assert-Ready 'AI model' @(Get-MissingForModel)
        $vendor = Get-Vendor
        Invoke-LiveTest @{
            SENTINEL_LIVE_LLM_PROVIDER = $vendor.Provider
            SENTINEL_LIVE_LLM_API_KEY  = Get-Setting "$($vendor.Prefix)_API_KEY"
            SENTINEL_LIVE_LLM_MODEL    = Get-Setting "$($vendor.Prefix)_MODEL"
            SENTINEL_LIVE_LLM_RUNS     = "$ModelRuns"
        } @('Sentinel.AgentTests') 'LiveLLM'
        exit $LASTEXITCODE
    }
    'github' {
        Assert-Ready 'GitHub App' @(Get-MissingForGitHub)
        $variables = @{ SENTINEL_GITHUB_LIVE = '1' }
        foreach ($name in 'SENTINEL_GITHUB_REPOSITORY', 'SENTINEL_GITHUB_TOKEN', 'SENTINEL_GITHUB_APP_ID', 'SENTINEL_GITHUB_INSTALLATION_ID', 'SENTINEL_GITHUB_PRIVATE_KEY_PATH') {
            $value = Get-Setting $name
            if ($value) { $variables[$name] = $value }
        }
        Invoke-LiveTest $variables @('Sentinel.ContractTests', 'Sentinel.IntegrationTests') 'GitHubLive'
        exit $LASTEXITCODE
    }
    'deploy' {
        Assert-Ready 'Deployment' @(Get-MissingForDeploy)
        $repo = Get-SentinelRepo
        $latest = { gh run list --repo $repo --workflow $Workflow --branch main --limit 1 --json databaseId --jq '.[0].databaseId // 0' }
        $before = & $latest
        gh workflow run $Workflow --repo $repo --ref main
        if ($LASTEXITCODE -ne 0) { exit 1 }
        $run = $before
        for ($i = 0; $i -lt 24 -and $run -eq $before; $i++) { Start-Sleep 5; $run = & $latest }
        if ($run -eq $before) { Write-Host "GitHub started no $Workflow run within 2 minutes."; exit 1 }
        Write-Host "Approve production here when staging is healthy: https://github.com/$repo/actions/runs/$run"
        gh run watch $run --repo $repo --exit-status
        exit $LASTEXITCODE
    }
}
