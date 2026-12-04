# PL-T26: after a version bump lands on main, the image is in GHCR and a staging deployment was reported.
# Run after merging a bump PR (.\scripts\bump-payments-version.ps1), or pass -RunId of that payments-cd run.
param([string]$RunId)
. "$PSScriptRoot/Common.ps1"
$run = if ($RunId) { gh run view $RunId --repo $Repo --json databaseId,url,headSha | ConvertFrom-Json } else { Get-LatestRun 'payments-cd' }
$jobs = Get-Jobs $run.databaseId
$build = $jobs | Where-Object name -eq 'build'
$staging = $jobs | Where-Object name -eq 'deploy-staging'
$version = (Get-Content (Join-Path $Root 'demo/PaymentsApi/version.txt') -Raw).Trim()
$tag = "$version-$($run.headSha.Substring(0, 7))"
$owner = $Repo.Split('/')[0]
docker manifest inspect "ghcr.io/$owner/payments-api:$tag" *> $null
$inGhcr = $LASTEXITCODE -eq 0
Write-Result 'PL-T26' ($build.conclusion -eq 'success' -and $staging.conclusion -eq 'success' -and $inGhcr) "build=$($build.conclusion), deploy-staging=$($staging.conclusion), ghcr $tag=$inGhcr" $run.url
