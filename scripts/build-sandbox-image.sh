#!/usr/bin/env bash
# Builds the sandbox image (PL-17, deep-end S1). Bash twin of scripts/build-sandbox-image.ps1.
# Copies ONLY the restore inputs of one .NET service (default: PaymentsApi): solutions, project files, Directory.*.props, global.json,
# packages.lock.json; into a temporary build context, restores them inside the image, and tags the image
# <repository>:<hash of those inputs> plus <repository>:current. Writes the tag to deploy/sandbox/current-tag.txt.
# Usage: scripts/build-sandbox-image.sh [source dir (default demo/PaymentsApi)] [repository (default sentinel-sandbox-payments)]
# Run it again whenever a package or lock file of that service changes. Name the image on Services > Fix settings.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SOURCE="${1:-$ROOT/demo/PaymentsApi}"
REPOSITORY="${2:-sentinel-sandbox-payments}"
SANDBOX_DIR="$ROOT/deploy/sandbox"

if [ ! -d "$SOURCE" ]; then echo "Source directory not found: $SOURCE" >&2; exit 1; fi
SOURCE="$(cd "$SOURCE" && pwd)"

ctx="$(mktemp -d)"
trap 'rm -rf "$ctx"' EXIT
mkdir -p "$ctx/restore" "$ctx/sandbox"

mapfile -t files < <(cd "$SOURCE" && find . -type d \( -name bin -o -name obj -o -name .git -o -name TestResults \) -prune -o \
  -type f \( -name '*.sln' -o -name '*.slnx' -o -name '*.csproj' -o -name 'Directory.Build.props' \
  -o -name 'Directory.Packages.props' -o -name 'global.json' -o -name 'packages.lock.json' \) -print \
  | sed 's|^\./||' | LC_ALL=C sort)
if [ "${#files[@]}" -eq 0 ]; then echo "No project files under $SOURCE" >&2; exit 1; fi
if ! printf '%s\n' "${files[@]}" | grep -q 'packages.lock.json$'; then
  echo "No packages.lock.json under $SOURCE: set RestorePackagesWithLockFile=true and restore once." >&2; exit 1
fi

for f in "${files[@]}"; do
  mkdir -p "$ctx/restore/$(dirname "$f")"
  cp "$SOURCE/$f" "$ctx/restore/$f"
done
cp "$SANDBOX_DIR/NuGet.Config" "$SANDBOX_DIR/run-tests.sh" "$ctx/sandbox/"

# Tag = hash of the restore inputs plus the image recipe, so the same inputs always give the same tag.
manifest="$( { for f in "${files[@]}"; do printf '%s  restore/%s\n' "$(sha256sum < "$SOURCE/$f" | cut -d' ' -f1)" "$f"; done
  for f in Dockerfile NuGet.Config run-tests.sh; do printf '%s  sandbox/%s\n' "$(sha256sum < "$SANDBOX_DIR/$f" | cut -d' ' -f1)" "$f"; done; } )"
hash="$(printf '%s\n' "$manifest" | sha256sum | cut -c1-12)"
tag="$REPOSITORY:$hash"

echo "Building $tag from ${#files[@]} restore inputs in $SOURCE"
docker build -f "$SANDBOX_DIR/Dockerfile" -t "$tag" -t "$REPOSITORY:current" "$ctx"

if [ "$SOURCE" = "$ROOT/demo/PaymentsApi" ]; then
  printf '%s\n' "$tag" > "$SANDBOX_DIR/current-tag.txt"
  echo "Wrote $SANDBOX_DIR/current-tag.txt"
fi
echo "$tag"
