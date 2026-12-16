#!/usr/bin/env bash
# Resets the demo to a clean, healthy state in under 90 s (PL-20, NFR-P8, deep-end R3). Twin of demo-reset.ps1;
# the steps (a..g) and the rules are described there and in docs/runbook.md. Needs docker, curl and jq; gh is
# optional (step b and the runner check are skipped without it).
#   ./scripts/demo-reset.sh                 # containers
#   SKIP_GITHUB=1 ./scripts/demo-reset.sh   # no gh calls
# Env: ENV_FILE (.env), SENTINEL_URL (http://127.0.0.1:$SENTINEL_API_PORT), SENTINEL_REPO, BUDGET_SECONDS (90), SKIP_DEPLOY=1,
#      LLM_HEALTH_URL (Dev 2's health endpoint), SENTINEL_WEBHOOK_TUNNEL (shown in the table).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="${ENV_FILE:-.env}"
case "$ENV_FILE" in /*) ENV_PATH="$ENV_FILE" ;; *) ENV_PATH="$ROOT/$ENV_FILE" ;; esac
[[ -f "$ENV_PATH" ]] || { echo "No $ENV_PATH. Run scripts/up-all.ps1 once first." >&2; exit 2; }
set -a
# shellcheck disable=SC1090
source <(grep -E '^[A-Za-z_][A-Za-z0-9_]*=' "$ENV_PATH" | sed 's/\r$//')
set +a

# shellcheck source=lib/repo.sh
source "$ROOT/scripts/lib/repo.sh"
REPO="$(sentinel_repo)"
API_URL="${SENTINEL_URL:-http://127.0.0.1:${SENTINEL_API_PORT:-8080}}"
WEB_URL="http://127.0.0.1:${SENTINEL_WEB_PORT:-5173}"
PROMETHEUS_URL="http://127.0.0.1:${PROMETHEUS_PORT:-9090}"
COLLECTOR_URL="http://127.0.0.1:${COLLECTOR_HEALTH_PORT:-13133}"
STAGING_PORT="${PAYMENTS_STAGING_PORT:-5101}"
PRODUCTION_PORT="${PAYMENTS_PRODUCTION_PORT:-5201}"
BUDGET="${BUDGET_SECONDS:-90}"
COMPOSE=(docker compose -f "$ROOT/deploy/compose.sentinel.yml" --env-file "$ENV_PATH")
GH=0
if [[ "${SKIP_GITHUB:-0}" != "1" ]] && command -v gh >/dev/null 2>&1; then GH=1; fi

start=$(date +%s.%N)
declare -a TIMINGS=() WARNINGS=() CHECKS=()
PROD_TAG=""
PROD_VERSION=""

elapsed_since() { echo "$(date +%s.%N) $1" | awk '{ printf "%.1f", $1 - $2 }'; }

step() {
  local name="$1"; shift
  local t0; t0=$(date +%s.%N)
  echo "== $name"
  if ! "$@"; then WARNINGS+=("$name"); echo "   WARN $name failed"; fi
  TIMINGS+=("$(printf '%-48s %6s s' "$name" "$(elapsed_since "$t0")")")
}

http_ok() { curl -fsS -o /dev/null --max-time "${2:-3}" "$1" 2>/dev/null; }

step_a() {
  local tools="$ROOT/demo/tools"
  if [[ -x "$tools/k6-stop.sh" ]]; then "$tools/k6-stop.sh"; else echo "   k6-stop.sh not found (Dev 3); skipped"; fi
  # Stops new leaks at once; step d then recreates the containers, which gives them a fresh pool.
  if [[ -n "${PAYMENTS_ADMIN_TOKEN:-}" ]]; then
    local port
    for port in "$STAGING_PORT" "$PRODUCTION_PORT"; do
      BASE_URL="http://127.0.0.1:$port" "$tools/bug-toggle.sh" off || echo "   no leak toggle on :$port; step d recreates it"
    done
  else
    echo "   PAYMENTS_ADMIN_TOKEN not set; step d turns the leak off by recreating the containers"
  fi
  pkill -x k6 2>/dev/null || true
  export PAYMENTS_LEAK_CONNECTIONS=false
}

step_b() {
  if [[ $GH -eq 0 ]]; then echo "   skipped (gh not available or SKIP_GITHUB=1)"; return 0; fi
  gh pr list --repo "$REPO" --label sentinel --state open --json number,headRefName \
    --jq '.[] | select(.headRefName | startswith("sentinel/fix-")) | .number' |
    while read -r pr; do
      gh pr close "$pr" --repo "$REPO" --delete-branch --comment "Closed by demo-reset (PL-20)." >/dev/null
      echo "   closed #$pr"
    done
  for status in in_progress queued waiting; do
    gh run list --repo "$REPO" --workflow payments-cd --status "$status" --json databaseId --jq '.[].databaseId' |
      while read -r run; do gh run cancel "$run" --repo "$REPO" >/dev/null; echo "   cancelled cd run $run"; done
  done
}

step_c() {
  local out line
  out=$("${COMPOSE[@]}" run --rm --no-deps sentinel-api demo-reset 2>&1) || { echo "$out" | tail -5; return 1; }
  line=$(grep '^DEMO-RESET ' <<<"$out" | tail -1)
  [[ -n "$line" ]] || { echo "   demo-reset printed no DEMO-RESET line"; return 1; }
  PROD_TAG=$(jq -r '.productionImageTag // empty' <<<"${line#DEMO-RESET }")
  PROD_VERSION=$(jq -r '.productionVersion // empty' <<<"${line#DEMO-RESET }")
  echo "   truncated $(jq -r .truncated <<<"${line#DEMO-RESET }") tables; last verified production: ${PROD_VERSION:-none} (${PROD_TAG:-none})"
}

step_d() {
  if [[ "${SKIP_DEPLOY:-0}" == "1" ]]; then echo "   skipped (SKIP_DEPLOY=1)"; return 0; fi
  local tag version
  if [[ -n "$PROD_TAG" ]]; then
    tag="${PROD_TAG##*:}"; version="$PROD_VERSION"
  elif [[ -n "${PAYMENTS_GOOD_TAG:-}" ]]; then
    tag="$PAYMENTS_GOOD_TAG"; version="${PAYMENTS_GOOD_VERSION:-}"
    echo "   no verified production deployment yet; using PAYMENTS_GOOD_TAG $tag"
  else
    echo "   no verified production deployment and no PAYMENTS_GOOD_TAG"; return 1
  fi
  PROD_VERSION="$version"
  for env in staging production; do
    # Recreate even when the tag is unchanged: leaked connections only go away with the process.
    DEPLOY_PULL=missing DEPLOY_RECREATE=1 "$ROOT/deploy/deploy.sh" "$env" "$tag" "$version"
    "$ROOT/deploy/smoke.sh" "$env"
  done
}

# PL-02: the worker's readiness endpoint is not published; ask the app inside its container (no curl in the image).
worker_ready() {
  "${COMPOSE[@]}" exec -T sentinel-worker dotnet Sentinel.Worker.dll healthcheck http://localhost:8081/health/ready >/dev/null 2>&1
}

step_e() {
  "${COMPOSE[@]}" restart sentinel-worker >/dev/null
  local deadline=$((SECONDS + 30))
  until http_ok "$API_URL/health/ready"; do
    (( SECONDS < deadline )) || { echo "   API not ready after 30 s"; return 1; }
    sleep 0.5
  done
  until worker_ready; do
    (( SECONDS < deadline )) || { echo "   worker not ready (/health/ready on :8081) after 30 s"; return 1; }
    sleep 0.5
  done
}

step_f() {
  if curl -fsS -o /dev/null --max-time 5 -X POST -g "$PROMETHEUS_URL/api/v1/admin/tsdb/delete_series?match[]={service_name=\"payments-api\"}"; then
    curl -fsS -o /dev/null --max-time 10 -X POST "$PROMETHEUS_URL/api/v1/admin/tsdb/clean_tombstones" || true
  else
    echo "   admin API not enabled or Prometheus down; chart keeps the old series"
  fi
  return 0
}

step "a) load off, bug toggle off" step_a
step "b) close Sentinel PRs, cancel cd runs" step_b
step "c) truncate runtime tables, re-seed" step_c
step "d) staging and production on the last good version" step_d
step "e) restart worker, wait for API and worker" step_e
step "f) flatten Prometheus (EXT)" step_f
total=$(elapsed_since "$start")

# g) readiness: name|state|detail. RED fails the reset; AMBER is optional.
check() { CHECKS+=("$1|$2|$3"); }
state() { if "$@"; then echo GREEN; else echo RED; fi; }
amber() { if "$@"; then echo GREEN; else echo AMBER; fi; }

check "API" "$(state http_ok "$API_URL/health/ready")" "$API_URL/health/ready"
check "Worker" "$(state worker_ready)" "/health/ready: postgres, job loop"
check "Web" "$(amber http_ok "$WEB_URL")" "$WEB_URL"
targets=$(curl -fsS --max-time 3 "$PROMETHEUS_URL/api/v1/targets?state=active" 2>/dev/null || echo '{}')
active=$(jq '[.data.activeTargets[]?] | length' <<<"$targets")
down=$(jq '[.data.activeTargets[]? | select(.health != "up")] | length' <<<"$targets")
if [[ "$active" -gt 0 && "$down" -eq 0 ]]; then p=GREEN; else p=RED; fi
check "Prometheus targets" "$p" "$active active, $down down"
check "Collector" "$(state http_ok "$COLLECTOR_URL")" "$COLLECTOR_URL"
for pair in "staging:$STAGING_PORT" "production:$PRODUCTION_PORT"; do
  name="${pair%%:*}"; port="${pair##*:}"
  v=$(curl -fsS --max-time 3 "http://127.0.0.1:$port/version" 2>/dev/null | { jq -r '.version? // .' 2>/dev/null || cat; } | tr -d '"[:space:]' || true)
  expected="${PROD_VERSION:-${PAYMENTS_GOOD_VERSION:-}}"
  if [[ -n "$v" && ( -z "$expected" || "$v" == "$expected" ) ]]; then s=GREEN; else s=RED; fi
  check "$name" "$s" "version ${v:-none} (expected ${expected:-any})"
done
if [[ $GH -eq 1 ]]; then
  online=$(gh api "repos/$REPO/actions/runners" --jq '[.runners[] | select(.status == "online") | select([.labels[].name] | index("sentinel-demo") or index("sentinel-demo-failover")) | .name] | join(", ")' 2>/dev/null || true)
  if [[ -n "$online" ]]; then r=GREEN; else r=RED; fi
  check "Runner online" "$r" "${online:-none}"
else
  check "Runner online" AMBER "not checked (SKIP_GITHUB=1)"
fi
key="${GITHUB_APP_KEY_FILE:-${SENTINEL_GITHUB_PRIVATE_KEY_PATH:-}}"
if [[ -n "${SENTINEL_GITHUB_APP_ID:-}" && -n "$key" && -f "$key" ]]; then a=GREEN; else a=AMBER; fi
check "GitHub App" "$a" "app id + key file present (token minted by the worker)"
check "Webhook path" GREEN "${SENTINEL_WEBHOOK_TUNNEL:+tunnel $SENTINEL_WEBHOOK_TUNNEL + }polling fallback (5 s)"
if [[ -n "${LLM_HEALTH_URL:-}" ]]; then
  check "LLM provider" "$(state http_ok "$LLM_HEALTH_URL" 5)" "$LLM_HEALTH_URL"
else
  check "LLM provider" AMBER "set LLM_HEALTH_URL to Dev 2's health endpoint"
fi
if docker image inspect sentinel-sandbox-payments:current >/dev/null 2>&1; then i=GREEN; else i=AMBER; fi
check "Sandbox image" "$i" "sentinel-sandbox-payments:current"

echo
printf '%s\n' "${TIMINGS[@]}"
printf '%-48s %6s s (budget %s s)\n\n' "TOTAL" "$total" "$BUDGET"
red=0
for c in "${CHECKS[@]}"; do
  IFS='|' read -r name s detail <<<"$c"
  printf '%-20s %-6s %s\n' "$name" "$s" "$detail"
  [[ "$s" == "RED" ]] && red=$((red + 1))
done
for w in "${WARNINGS[@]+"${WARNINGS[@]}"}"; do echo "WARN $w"; done

over=$(awk -v t="$total" -v b="$BUDGET" 'BEGIN { print (t > b) ? 1 : 0 }')
if [[ $red -gt 0 || $over -eq 1 || ${#WARNINGS[@]} -gt 0 ]]; then
  echo "NOT READY ($red red, ${#WARNINGS[@]} step warnings, ${total} s)"
  exit 1
fi
echo "READY in ${total} s"
