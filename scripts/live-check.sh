#!/usr/bin/env bash
# Checks the parts that only a real account can prove: a live AI model, the GitHub App and a real deployment.
# Bash twin of live-check.ps1. Names what is missing, never prints a value. A check whose settings are missing is not
# run and the script ends with 1, so "passed" always means it really ran.
#
#   ./scripts/live-check.sh                 what is ready and what is missing (changes nothing)
#   ./scripts/live-check.sh model           replays INC-1042 against the live model (uses paid tokens)
#   ./scripts/live-check.sh github          opens a real PR with the App, checks it, closes it and deletes its branch
#   ./scripts/live-check.sh deploy          starts payments-cd on main; production still waits for your approval
#
# Settings come from the environment, else from .env (ENV_FILE=other to change). MODEL_RUNS sets the model runs (3).
set -euo pipefail

WHAT="${1:-check}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ENV_FILE="${ENV_FILE:-$ROOT/.env}"
MODEL_RUNS="${MODEL_RUNS:-3}"
WORKFLOW="payments-cd"
# shellcheck source=scripts/lib/repo.sh
source "$ROOT/scripts/lib/repo.sh"

case "$WHAT" in check|model|github|deploy) ;; *) echo "Usage: $0 [check|model|github|deploy]" >&2; exit 2 ;; esac

# The environment wins over the file. Only the names asked for are looked at.
setting() {
  local name="$1" value="${!1:-}"
  if [[ -z "$value" && -f "$ENV_FILE" ]]; then
    value="$(sed -nE "s/^[[:space:]]*${name}[[:space:]]*=[[:space:]]*//p" "$ENV_FILE" | tail -n1 | tr -d '\r' \
      | sed -E "s/[[:space:]]+#.*$//; s/[[:space:]]+$//; s/^\"(.*)\"$/\1/; s/^'(.*)'$/\1/")"
  fi
  printf '%s' "$value"
}

missing=()
need() { missing+=("$1"); }

check_model() {
  missing=()
  PROVIDER="$(setting SENTINEL_LLM_PROVIDER)"; PROVIDER="${PROVIDER:-Gemini}"
  case "${PROVIDER,,}" in
    gemini) VENDOR=GEMINI ;; anthropic) VENDOR=ANTHROPIC ;; openai) VENDOR=OPENAI ;;
    *) VENDOR=""; need "SENTINEL_LLM_PROVIDER must be Gemini, Anthropic or OpenAI" ;;
  esac
  if [[ -n "$VENDOR" && -z "$(setting "${VENDOR}_API_KEY")" ]]; then need "${VENDOR}_API_KEY"; fi
}

check_github() {
  missing=()
  [[ -n "$(setting SENTINEL_GITHUB_REPOSITORY)" ]] || need SENTINEL_GITHUB_REPOSITORY
  [[ -z "$(setting SENTINEL_GITHUB_TOKEN)" ]] || return 0
  local name key
  for name in SENTINEL_GITHUB_APP_ID SENTINEL_GITHUB_INSTALLATION_ID SENTINEL_GITHUB_PRIVATE_KEY_PATH; do
    [[ -n "$(setting "$name")" ]] || need "$name"
  done
  key="$(setting SENTINEL_GITHUB_PRIVATE_KEY_PATH)"
  if [[ -n "$key" && ! -f "$key" ]]; then need "SENTINEL_GITHUB_PRIVATE_KEY_PATH names a file that does not exist"; fi
}

check_deploy() {
  missing=()
  if ! gh auth status >/dev/null 2>&1; then need "gh auth login"; return 0; fi
  REPO="$(sentinel_repo)"
  local environment names name url online
  for environment in staging production production-rollback; do
    names="$(gh secret list --env "$environment" --repo "$REPO" --json name --jq '.[].name' 2>/dev/null || true)"
    grep -qx SENTINEL_TOKEN <<<"$names" || need "secret SENTINEL_TOKEN in the GitHub environment '$environment'"
  done
  names="$(gh variable list --repo "$REPO" --json name --jq '.[].name' 2>/dev/null || true)"
  for name in SENTINEL_URL PAYMENTS_SERVICE_ID; do grep -qx "$name" <<<"$names" || need "repository variable $name"; done
  online="$(gh api "repos/$REPO/actions/runners" --jq '[.runners[] | select(.status == "online")] | length' 2>/dev/null || echo 0)"
  [[ "$online" -gt 0 ]] || need "an online self-hosted runner"
  url="$(gh variable get SENTINEL_URL --repo "$REPO" 2>/dev/null || true)"
  if [[ -n "$url" ]] && ! curl -fsS --max-time 5 "$url/health/live" >/dev/null 2>&1; then
    need "a running Sentinel API at the address in SENTINEL_URL"
  fi
}

report() {
  if [[ ${#missing[@]} -eq 0 ]]; then echo "READY    $1"; return 0; fi
  echo "MISSING  $1"
  printf '           - %s\n' "${missing[@]}"
  return 1
}

require() { report "$1" || { echo "Not run. Steps: docs/handover/manual-steps.md section 14." >&2; exit 1; }; }

live_tests() { dotnet test --project "$ROOT/tests/$1" --filter-trait "Category=$2"; }

case "$WHAT" in
  check)
    ready=0
    check_model; report "AI model" || ready=1
    check_github; report "GitHub App" || ready=1
    check_deploy; report "Deployment" || ready=1
    exit "$ready"
    ;;
  model)
    check_model; require "AI model"
    SENTINEL_LIVE_LLM_PROVIDER="$PROVIDER"
    SENTINEL_LIVE_LLM_API_KEY="$(setting "${VENDOR}_API_KEY")"
    SENTINEL_LIVE_LLM_MODEL="$(setting "${VENDOR}_MODEL")"
    SENTINEL_LIVE_LLM_RUNS="$MODEL_RUNS"
    export SENTINEL_LIVE_LLM_PROVIDER SENTINEL_LIVE_LLM_API_KEY SENTINEL_LIVE_LLM_MODEL SENTINEL_LIVE_LLM_RUNS
    live_tests Sentinel.AgentTests LiveLLM
    ;;
  github)
    check_github; require "GitHub App"
    for name in SENTINEL_GITHUB_REPOSITORY SENTINEL_GITHUB_TOKEN SENTINEL_GITHUB_APP_ID SENTINEL_GITHUB_INSTALLATION_ID SENTINEL_GITHUB_PRIVATE_KEY_PATH; do
      value="$(setting "$name")"
      if [[ -n "$value" ]]; then export "$name=$value"; fi
    done
    export SENTINEL_GITHUB_LIVE=1
    live_tests Sentinel.ContractTests GitHubLive
    live_tests Sentinel.IntegrationTests GitHubLive
    ;;
  deploy)
    check_deploy; require "Deployment"
    latest() { gh run list --repo "$REPO" --workflow "$WORKFLOW" --branch main --limit 1 --json databaseId --jq '.[0].databaseId // 0'; }
    before="$(latest)"
    gh workflow run "$WORKFLOW" --repo "$REPO" --ref main
    run="$before"
    for _ in {1..24}; do
      sleep 5
      run="$(latest)"
      [[ "$run" == "$before" ]] || break
    done
    [[ "$run" != "$before" ]] || { echo "GitHub started no $WORKFLOW run within 2 minutes." >&2; exit 1; }
    echo "Approve production here when staging is healthy: https://github.com/$REPO/actions/runs/$run"
    gh run watch "$run" --repo "$REPO" --exit-status
    ;;
esac
