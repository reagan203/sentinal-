#!/usr/bin/env bash
# Sentinel deployment gate (PL-12, SRS 11.3). Polls GET /api/v1/deployments/{id}/verification every 5 s:
#   Passed -> exit 0; Failed or Inconclusive -> print reason, baseline and post, exit 1; no verdict in 300 s -> exit 1.
# Usage: sentinel-gate.sh <deploymentId>     Env: SENTINEL_URL, SENTINEL_TOKEN, GATE_TIMEOUT_SECONDS (300), GATE_POLL_SECONDS (5)
set -euo pipefail

# The token reaches curl through a config on stdin: never on the command line (visible in ps) or in logs.
auth() { printf 'header = "Authorization: Bearer %s"\n' "$SENTINEL_TOKEN"; }

ID="${1:?usage: sentinel-gate.sh <deploymentId>}"
: "${SENTINEL_URL:?SENTINEL_URL is required}" "${SENTINEL_TOKEN:?SENTINEL_TOKEN is required}"
TIMEOUT="${GATE_TIMEOUT_SECONDS:-300}"
POLL="${GATE_POLL_SECONDS:-5}"
deadline=$((SECONDS + TIMEOUT))

while :; do
  response="$(auth | curl -sS --fail-with-body --retry 3 --retry-all-errors --max-time 10 --config - \
    "$SENTINEL_URL/api/v1/deployments/$ID/verification")" || { echo "gate: request failed: $response" >&2; exit 1; }
  result="$(jq -r '.result' <<<"$response")"
  case "$result" in
    Passed)
      echo "gate: Passed ($(jq -r '.reason' <<<"$response"))"
      exit 0 ;;
    Failed|Inconclusive)
      echo "gate: $result: $(jq -r '.reason' <<<"$response")" >&2
      jq -r '"  baseline: error \(.baseline.errorRate)  p95 \(.baseline.p95Ms) ms  pool \(.baseline.poolPct)%",
             "  post:     error \(.post.errorRate)  p95 \(.post.p95Ms) ms  pool \(.post.poolPct)%"' <<<"$response" >&2
      exit 1 ;;
    Pending|"") ;;
    *) echo "gate: unexpected result '$result'" >&2; exit 1 ;;
  esac
  if (( SECONDS >= deadline )); then
    echo "gate: no verdict for deployment $ID after ${TIMEOUT}s" >&2
    exit 1
  fi
  echo "gate: Pending ($((deadline - SECONDS))s left)"
  sleep "$POLL"
done
