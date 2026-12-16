# Builds the sandbox image (PL-17, deep-end S1). PowerShell twin of scripts/build-sandbox-image.sh.
# Copies ONLY the restore inputs of one .NET service (default: PaymentsApi): solutions, project files, Directory.*.props, global.json,
# packages.lock.json; into a temporary build context, restores them inside the image, and tags the image
# <repository>:<hash of those inputs> plus <repository>:current. Writes the tag to deploy/sandbox/current-tag.txt.
# Run it again whenever a package or lock file of that service changes. Name the image on Services > Fix settings.
#   .\scripts\build-sandbox-image.ps1
#   .\scripts\build-sandbox-image.ps1 -Source tests\fixtures\sandbox-payments\demo\PaymentsApi -Repository sentinel-sandbox-fixture
[CmdletBinding()]
param(
    [string]$Source,
    [string]$Repository = "sentinel-sandbox-payments"
)
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$sandboxDir = Join-Path $root "deploy\sandbox"
$default = Join-Path $root "demo\PaymentsApi"
if (-not $Source) { $Source = $default }
if (-not (Test-Path $Source -PathType Container)) { throw "Source directory not found: $Source" }
$Source = (Resolve-Path $Source).Path.TrimEnd('\')

$names = @('*.sln', '*.slnx', '*.csproj', 'Directory.Build.props', 'Directory.Packages.props', 'global.json', 'packages.lock.json')
$skip = '\\(bin|obj|\.git|TestResults)\\'
$files = [string[]]@(Get-ChildItem -Path $Source -Recurse -File -Include $names |
    Where-Object { $_.FullName -notmatch $skip } |
    ForEach-Object { $_.FullName.Substring($Source.Length + 1).Replace('\', '/') })
if ($files.Count -eq 0) { throw "No project files under $Source" }
if (-not ($files | Where-Object { $_ -like '*packages.lock.json' })) {
    throw "No packages.lock.json under ${Source}: set RestorePackagesWithLockFile=true and restore once."
}
[Array]::Sort($files, [StringComparer]::Ordinal)

$ctx = Join-Path ([IO.Path]::GetTempPath()) ("sentinel-sbx-" + [Guid]::NewGuid().ToString("N").Substring(0, 12))
try {
    New-Item -ItemType Directory -Force (Join-Path $ctx "sandbox") | Out-Null
    foreach ($f in $files) {
        $target = Join-Path $ctx ("restore/" + $f)
        New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
        Copy-Item (Join-Path $Source $f) $target
    }
    Copy-Item (Join-Path $sandboxDir "NuGet.Config"), (Join-Path $sandboxDir "run-tests.sh") (Join-Path $ctx "sandbox")

    # Tag = hash of the restore inputs plus the image recipe (same manifest format as the .sh twin).
    $lines = foreach ($f in $files) { "{0}  restore/{1}" -f (Get-FileHash -Algorithm SHA256 (Join-Path $Source $f)).Hash.ToLowerInvariant(), $f }
    $lines += foreach ($f in 'Dockerfile', 'NuGet.Config', 'run-tests.sh') { "{0}  sandbox/{1}" -f (Get-FileHash -Algorithm SHA256 (Join-Path $sandboxDir $f)).Hash.ToLowerInvariant(), $f }
    $manifest = [Text.Encoding]::UTF8.GetBytes((($lines -join "`n") + "`n"))
    $sha = [Security.Cryptography.SHA256]::Create()
    $hash = (-join ($sha.ComputeHash($manifest) | ForEach-Object { $_.ToString("x2") })).Substring(0, 12)
    $tag = "${Repository}:$hash"

    Write-Host "Building $tag from $($files.Count) restore inputs in $Source"
    # BuildKit writes progress to stderr; Windows PowerShell would turn that into terminating errors under Stop.
    $ErrorActionPreference = "Continue"
    docker build -f (Join-Path $sandboxDir "Dockerfile") -t $tag -t "${Repository}:current" $ctx
    $code = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    if ($code -ne 0) { throw "docker build failed ($code)" }

    if ($Source -eq $default) {
        Set-Content -Path (Join-Path $sandboxDir "current-tag.txt") -Value $tag -Encoding ascii
        Write-Host "Wrote deploy\sandbox\current-tag.txt"
    }
    $tag
}
finally {
    Remove-Item -Recurse -Force $ctx -ErrorAction SilentlyContinue
}
