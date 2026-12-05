<#
.SYNOPSIS
  Prepares the second (failover) laptop for the demo (PL-20). Run it on that laptop, in PowerShell.
.DESCRIPTION
  1. Clones the repo (or updates it) into -Path.
  2. Checks the tools: git, gh, docker, docker compose, dotnet 10, node.
  3. Pulls the Sentinel and PaymentsApi images from GHCR (needs `gh auth login` with read:packages if private).
  4. Checks that .env exists. It is delivered out of band (USB stick or password manager), never through git or chat.
  5. Prints the runner commands for a second self-hosted runner labelled sentinel-demo-failover, stopped by
     default. Registering it needs a token from GitHub settings, so you run those lines yourself in WSL.
  Switching over is in docs/runbook.md, "Switch to failover".
.EXAMPLE
  .\scripts\failover-setup.ps1 -Path C:\demo\sentinal
#>
param(
    [string]$Path = (Join-Path $HOME 'sentinal'),
    [string]$Repo = $(if ($env:SENTINEL_REPO) { $env:SENTINEL_REPO } else { 'reagan203/sentinal-' }),
    [string]$Owner = $(if ($env:GH_OWNER) { $env:GH_OWNER } else { 'reagan203' }),
    [string]$PaymentsTag = $env:PAYMENTS_GOOD_TAG
)
$ErrorActionPreference = 'Stop'
$ok = $true
function Report([string]$Name, [bool]$Pass, [string]$Detail) {
    Write-Host ('{0,-22} {1,-4} {2}' -f $Name, $(if ($Pass) { 'OK' } else { 'MISS' }), $Detail) -ForegroundColor $(if ($Pass) { 'Green' } else { 'Red' })
    if (-not $Pass) { $script:ok = $false }
}

Write-Host '== Tools' -ForegroundColor Cyan
foreach ($t in 'git', 'gh', 'docker', 'dotnet', 'node') {
    $cmd = Get-Command $t -ErrorAction SilentlyContinue
    Report $t ([bool]$cmd) $(if ($cmd) { $cmd.Source } else { 'install it (see DEV1-PLAYBOOK Step 0)' })
}
$sdks = (dotnet --list-sdks 2>$null) -join ' '
Report 'dotnet 10 SDK' ($sdks -match '\b10\.') $sdks
docker compose version *> $null; Report 'docker compose' ($LASTEXITCODE -eq 0) ''
docker info *> $null; Report 'docker engine' ($LASTEXITCODE -eq 0) 'Docker Desktop running, WSL2 engine'

Write-Host '== Repository' -ForegroundColor Cyan
if (Test-Path (Join-Path $Path '.git')) { git -C $Path pull --ff-only --quiet }
else { gh repo clone $Repo $Path -- --quiet }
Report 'clone' (Test-Path (Join-Path $Path '.git')) $Path

Write-Host '== Images' -ForegroundColor Cyan
$images = @("ghcr.io/$Owner/sentinel-api:latest", "ghcr.io/$Owner/sentinel-worker:latest")
if ($PaymentsTag) { $images += "ghcr.io/$Owner/payments-api:$PaymentsTag" }
foreach ($image in $images) {
    docker pull --quiet $image *> $null
    Report ($image -split '/')[-1] ($LASTEXITCODE -eq 0) $image
}
Write-Host '   No GHCR images yet? Build locally instead: docker compose -f deploy/compose.sentinel.yml build'

Write-Host '== Secrets' -ForegroundColor Cyan
Report '.env' (Test-Path (Join-Path $Path '.env')) 'copy it from the primary laptop out of band (never git or chat)'

Write-Host ''
Write-Host '== Second runner (run inside WSL Ubuntu on THIS laptop; leave it stopped until a failover)' -ForegroundColor Cyan
@"
# GitHub -> Settings -> Actions -> Runners -> New self-hosted runner -> Linux x64; use its download lines, then:
./config.sh --url https://github.com/$Repo --token <token from that page> --labels sentinel-demo-failover --name sentinel-failover --unattended
sudo ./svc.sh install
sudo ./svc.sh stop        # stopped by default; docs/runbook.md "Switch to failover" starts it
"@ | Write-Host

if (-not $ok) { Write-Host 'Failover laptop NOT ready (see MISS lines).' -ForegroundColor Red; exit 1 }
Write-Host 'Failover laptop ready.' -ForegroundColor Green
