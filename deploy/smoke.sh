#!/usr/bin/env bash
# Smoke test for one PaymentsApi environment (PL-13, PL-T24):
#   /health answers 200, /version matches the APP_VERSION of the running container, and the API talks to its
#   own environment's database container (never the other environment's).
# Usage: deploy/smoke.sh <staging|production>
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
case "${1:?usage: smoke.sh <staging|production>}" in
  staging)    PROJECT=payments-staging; OTHER=payments-prod;    PORT="${PAYMENTS_STAGING_PORT:-5101}" ;;
  production) PROJECT=payments-prod;    OTHER=payments-staging; PORT="${PAYMENTS_PRODUCTION_PORT:-5201}" ;;
  *) echo "environment must be staging or production" >&2; exit 2 ;;
esac

fail() { echo "FAIL $1: $2" >&2; exit 1; }

code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "http://127.0.0.1:$PORT/health" || true)"
[[ "$code" == 200 ]] || fail "$1" "/health returned $code"

api="$(docker ps -q --filter "label=com.docker.compose.project=$PROJECT" --filter "label=com.docker.compose.service=payments-api")"
[[ -n "$api" ]] || fail "$1" "no payments-api container in project $PROJECT"
expected="$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$api" | sed -n 's/^APP_VERSION=//p')"
actual="$("$ROOT/deploy/version.sh" "http://127.0.0.1:$PORT/version")"
[[ -n "$expected" && "$actual" == "$expected" ]] || fail "$1" "/version is '$actual', container APP_VERSION is '$expected'"

db="$(docker ps -q --filter "label=com.docker.compose.project=$PROJECT" --filter "label=com.docker.compose.service=payments-db")"
other_db="$(docker ps -q --filter "label=com.docker.compose.project=$OTHER" --filter "label=com.docker.compose.service=payments-db")"
[[ -n "$db" ]] || fail "$1" "no payments-db container in project $PROJECT"
[[ "$db" != "$other_db" ]] || fail "$1" "shares its database container with $OTHER"
# The API's "payments-db" must resolve to this project's db container on the project network.
db_ip="$(docker inspect --format "{{(index .NetworkSettings.Networks \"${PROJECT}_default\").IPAddress}}" "$db")"
api_sees="$(docker exec "$api" getent hosts payments-db 2>/dev/null | awk '{print $1}' || true)"
if [[ -n "$api_sees" ]]; then
  [[ "$api_sees" == "$db_ip" ]] || fail "$1" "payments-db resolves to $api_sees, expected $db_ip"
fi
docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$api" | grep -q '^ConnectionStrings__Payments=Host=payments-db;' \
  || fail "$1" "ConnectionStrings__Payments does not point at payments-db"

echo "OK $1: health 200, version $actual, own database $(docker inspect --format '{{.Name}}' "$db")"
