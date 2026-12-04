#!/usr/bin/env bash
# POST /api/v1/deployments (SRS 10.4) with the pipeline token; prints the new deployment id.
# Usage: report-deployment.sh <environment> <version> <commitSha> <imageTag> <Normal|Fix|Rollback> [remediationId]
# Env: SENTINEL_URL, SENTINEL_TOKEN, SERVICE_ID (uuid or name; default payments-api), GITHUB_RUN_ID (optional).
set -euo pipefail

# The token reaches curl through a config on stdin: never on the command line (visible in ps) or in logs.
auth() { printf 'header = "Authorization: Bearer %s"\n' "$SENTINEL_TOKEN"; }
: "${SENTINEL_URL:?SENTINEL_URL is required}" "${SENTINEL_TOKEN:?SENTINEL_TOKEN is required}"

body="$(jq -n \
  --arg serviceId "${SERVICE_ID:-payments-api}" --arg environment "$1" --arg version "$2" --arg commitSha "$3" \
  --arg imageTag "$4" --arg type "$5" --arg remediationId "${6:-}" --arg runId "${GITHUB_RUN_ID:-}" \
  '{serviceId: $serviceId, environment: $environment, version: $version, commitSha: $commitSha, imageTag: $imageTag,
    type: $type, pipelineRunId: (if $runId == "" then null else ($runId | tonumber) end),
    remediationId: (if $remediationId == "" then null else $remediationId end)}')"

response="$(auth | curl -sS --fail-with-body --retry 3 --retry-all-errors --max-time 10 --config - \
  -H 'Content-Type: application/json' -d "$body" "$SENTINEL_URL/api/v1/deployments")"
jq -er '.id' <<<"$response"
