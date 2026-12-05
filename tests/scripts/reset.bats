#!/usr/bin/env bats
# PL-T43 (Smoke): the demo reset brings everything back in under 90 s, three times in a row, with both environments
# on the expected version and zero incidents. Needs the full demo stack (scripts/up-all.ps1) and jq. Run from the
# repo root in WSL:
#   bats tests/scripts/reset.bats
# Set SKIP_GITHUB=1 to leave GitHub alone (no PRs closed, no runner check).

setup_file() {
  export ROOT="$(cd "$BATS_TEST_DIRNAME/../.." && pwd)"
  export SENTINEL_URL="${SENTINEL_URL:-http://localhost:8080}"
  # The viewer login needs SENTINEL_SEED_PASSWORD from the same env file the reset uses.
  local env_path="$ROOT/${ENV_FILE:-.env}"
  if [[ -z "${SENTINEL_SEED_PASSWORD:-}" && -f "$env_path" ]]; then
    export SENTINEL_SEED_PASSWORD="$(grep -E '^SENTINEL_SEED_PASSWORD=' "$env_path" | tail -1 | cut -d= -f2- | tr -d '\r')"
  fi
}

assert_reset() {
  local t0=$SECONDS
  run "$ROOT/scripts/demo-reset.sh"
  local took=$((SECONDS - t0))
  echo "$output" >&3
  [ "$status" -eq 0 ]
  [ "$took" -lt 90 ]
  [[ "$output" == *"READY in"* ]]
}

assert_clean() {
  local token total staging production
  token=$(curl -fsS -X POST "$SENTINEL_URL/api/v1/auth/login" -H 'Content-Type: application/json' \
    -d "{\"email\":\"${SENTINEL_VIEWER_EMAIL:-viewer@acme.test}\",\"password\":\"$SENTINEL_SEED_PASSWORD\"}" | jq -r .accessToken)
  total=$(curl -fsS "$SENTINEL_URL/api/v1/incidents?page=1&pageSize=1" -H "Authorization: Bearer $token" | jq .total)
  [ "$total" -eq 0 ]
  staging=$(curl -fsS http://localhost:5101/version | jq -r '.version? // .')
  production=$(curl -fsS http://localhost:5201/version | jq -r '.version? // .')
  [ -n "$staging" ]
  [ "$staging" = "$production" ]
}

@test "PL-T43 reset 1 of 3 under 90 s, clean" {
  assert_reset
  assert_clean
}

@test "PL-T43 reset 2 of 3 under 90 s, clean" {
  assert_reset
  assert_clean
}

@test "PL-T43 reset 3 of 3 under 90 s, clean" {
  assert_reset
  assert_clean
}
