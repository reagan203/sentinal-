#!/usr/bin/env bash
# PL-10 crash test (bash twin of kill-worker-test.ps1): a job survives its worker being killed with kill -9.
# Needs the dev stack up (scripts/dev.sh up) and the API running in Development (scripts/dev.sh api).
# Usage: scripts/kill-worker-test.sh [api-url] [env-file] [sleep-seconds]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
API_URL="${1:-http://localhost:8080}"
ENV_FILE="${2:-$ROOT/.env}"
SLEEP_SECONDS="${3:-15}"
[[ -f "$ENV_FILE" ]] || { echo "No $ENV_FILE. Copy .env.example to .env (or pass .env.example)." >&2; exit 1; }
COMPOSE=(docker compose -f "$ROOT/docker-compose.dev.yml" --env-file "$ENV_FILE")

set -a
# shellcheck disable=SC1090
source <(grep -v '^\s*#' "$ENV_FILE" | grep '=')
set +a
export ConnectionStrings__Sentinel="${ConnectionStrings__Sentinel:-Host=127.0.0.1;Port=${POSTGRES_PORT:-5432};Database=sentinel;Username=${POSTGRES_USER:-sentinel};Password=${POSTGRES_PASSWORD:-}}"

job_row() {
  echo "select \"Status\", coalesce(\"LeaseOwner\", '-'), \"FencingToken\", \"Attempts\" from \"Jobs\" where \"Id\" = '$1'" \
    | "${COMPOSE[@]}" exec -T postgres psql -U sentinel -d sentinel -tA -F ' | '
}

wait_status() {
  local id="$1" status="$2" seconds="$3" row deadline=$((SECONDS + $3))
  while (( SECONDS < deadline )); do
    row="$(job_row "$id")"
    [[ "$row" == "$status |"* ]] && { echo "$row"; return 0; }
    sleep 0.5
  done
  echo "Job $id did not reach $status within $seconds s (last: $row)" >&2
  return 1
}

start_worker() {
  local name="$1" log="${TMPDIR:-/tmp}/sentinel-$1.log"
  DOTNET_ENVIRONMENT=Development Sentinel__Jobs__WorkerId="$name" \
    Sentinel__Jobs__LeaseDuration=00:00:10 Sentinel__Jobs__HeartbeatInterval=00:00:03 \
    dotnet "$DLL" >"$log" 2>&1 &
  echo "Started $name (pid $!); log: $log" >&2
  echo $!
}

curl -fsS -o /dev/null "$API_URL/health" || { echo "The API is not reachable at $API_URL. Start it in Development first." >&2; exit 1; }

echo "== Building the worker"
dotnet build "$ROOT/src/Sentinel.Worker" -c Debug -nologo -v quiet >/dev/null
DLL="$ROOT/src/Sentinel.Worker/bin/Debug/net10.0/Sentinel.Worker.dll"

FIRST="$(start_worker worker-1)"
SECOND=""
trap 'kill -9 $FIRST $SECOND 2>/dev/null || true' EXIT

echo "== Enqueuing a ${SLEEP_SECONDS} s dev.sleep job"
ID="$(curl -fsS -X POST "$API_URL/api/v1/dev/jobs" -H 'Content-Type: application/json' \
  -d "{\"kind\":\"dev.sleep\",\"payload\":{\"seconds\":$SLEEP_SECONDS}}" | sed -E 's/.*"id":"([^"]+)".*/\1/')"
echo "Job $ID"

echo "== Running on the first worker (Status | LeaseOwner | FencingToken | Attempts):"
wait_status "$ID" Running 60

echo "== kill -9 worker-1"
kill -9 "$FIRST"
job_row "$ID"

SECOND="$(start_worker worker-2)"
echo "== Done:"
DONE="$(wait_status "$ID" Done $((SLEEP_SECONDS + 60)))"
echo "$DONE"
[[ "$DONE" == "Done | worker-2 | "* ]] || { echo "Unexpected final state" >&2; exit 1; }
echo "PASS: the job resumed on another worker after kill -9."
