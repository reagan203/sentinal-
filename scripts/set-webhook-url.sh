#!/usr/bin/env bash
# Points the GitHub App's webhook at a new URL (PL-15). Bash twin of scripts/set-webhook-url.ps1.
# Usage: scripts/set-webhook-url.sh https://<random>.trycloudflare.com [--dry-run]
# Env: SENTINEL_GITHUB_APP_ID, SENTINEL_GITHUB_PRIVATE_KEY_PATH (optional SENTINEL_GITHUB_WEBHOOK_SECRET).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
URL="${1:?usage: scripts/set-webhook-url.sh https://<host> [--dry-run]}"
shift
# Bare host: append the webhook route.
if [[ "$URL" =~ ^https://[^/]+/?$ ]]; then URL="${URL%/}/api/v1/webhooks/github"; fi
exec dotnet run "$ROOT/scripts/tools/SetWebhookUrl.cs" -- "$URL" "$@"
