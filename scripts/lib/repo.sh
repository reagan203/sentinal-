#!/usr/bin/env bash
# Sourced by deploy/ and scripts/: which GitHub repository and image owner this clone belongs to, so no script
# hardcodes one. Order: environment, GitHub Actions, the origin remote.
set -euo pipefail

sentinel_repo() {
  local slug="${SENTINEL_REPO:-${GITHUB_REPOSITORY:-}}" url
  if [[ -z "$slug" ]]; then
    url="$(git -C "$(dirname "${BASH_SOURCE[0]}")" config --get remote.origin.url || true)"
    # git@host:owner/name.git, ssh://host:443/owner/name.git and https://host/owner/name all end in owner/name.
    slug="$(sed -nE 's#^.*[:/]([^/:]+/[^/]+)$#\1#p' <<<"${url%.git}")"
  fi
  [[ -n "$slug" ]] || { echo "Cannot tell which GitHub repository this is: set SENTINEL_REPO=owner/name." >&2; return 1; }
  printf '%s\n' "$slug"
}

# GHCR only accepts lower-case owners.
sentinel_owner() {
  local owner="${GH_OWNER:-}"
  if [[ -z "$owner" ]]; then owner="$(sentinel_repo)" || return 1; fi
  owner="${owner%%/*}"
  printf '%s\n' "${owner,,}"
}
