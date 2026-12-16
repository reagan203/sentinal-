# Dot-sourced by deploy/ and scripts/ (twin of repo.sh): which GitHub repository and image owner this clone belongs
# to, so no script hardcodes one. Order: environment, GitHub Actions, the origin remote.

function Get-SentinelRepo {
    if ($env:SENTINEL_REPO) { return $env:SENTINEL_REPO }
    if ($env:GITHUB_REPOSITORY) { return $env:GITHUB_REPOSITORY }
    $url = "$(git -C $PSScriptRoot config --get remote.origin.url)" -replace '\.git$', ''
    # git@host:owner/name, ssh://host:443/owner/name and https://host/owner/name all end in owner/name.
    if ($url -match '[:/]([^/:]+/[^/]+)$') { return $Matches[1] }
    throw 'Cannot tell which GitHub repository this is: set SENTINEL_REPO=owner/name.'
}

function Get-SentinelOwner {
    # GHCR only accepts lower-case owners.
    $owner = if ($env:GH_OWNER) { $env:GH_OWNER } else { (Get-SentinelRepo).Split('/')[0] }
    return $owner.ToLowerInvariant()
}
