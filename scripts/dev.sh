#!/usr/bin/env bash
# Sentinel developer stack helper (J-06). Same subcommands as scripts/dev.ps1.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
[ -f "$ROOT/.env" ] || { cp "$ROOT/.env.example" "$ROOT/.env"; echo "Created .env from .env.example"; }
set -a
# shellcheck disable=SC1091
. "$ROOT/.env"
set +a
export ConnectionStrings__Sentinel="${SENTINEL_DB:-}"
export Sentinel__Ingest__CollectorToken="${COLLECTOR_TOKEN:-}"
compose() { docker compose -f "$ROOT/docker-compose.dev.yml" --env-file "$ROOT/.env" "$@"; }

ensure_network() {
  docker network inspect sentinel-net >/dev/null 2>&1 || { docker network create sentinel-net >/dev/null; echo "Created docker network sentinel-net"; }
}

wait_stack() {
  local deadline=$((SECONDS + 120))
  until compose ps --format '{{.Service}} {{.Health}}' postgres | grep -q healthy; do
    [ $SECONDS -lt $deadline ] || { echo "Timed out waiting for postgres" >&2; exit 1; }; sleep 2
  done; echo "postgres healthy"
  until curl -fsS "http://127.0.0.1:${COLLECTOR_HEALTH_PORT:-13133}" >/dev/null 2>&1; do
    [ $SECONDS -lt $deadline ] || { echo "Timed out waiting for otel-collector" >&2; exit 1; }; sleep 2
  done; echo "otel-collector healthy"
  until curl -fsS "http://127.0.0.1:${PROMETHEUS_PORT:-9090}/-/ready" >/dev/null 2>&1; do
    [ $SECONDS -lt $deadline ] || { echo "Timed out waiting for prometheus" >&2; exit 1; }; sleep 2
  done; echo "prometheus healthy"
}

cmd="${1:-help}"; shift || true
case "$cmd" in
  up)      ensure_network; compose up -d "$@" ;;
  down)    compose down "$@" ;;
  reset)   compose down -v; ensure_network; compose up -d ;;
  logs)    compose logs -f --tail 200 "$@" ;;
  ps)      compose ps ;;
  wait)    wait_stack ;;
  migrate) dotnet run --project "$ROOT/src/Sentinel.Api" -- migrate ;;
  seed)    dotnet run --project "$ROOT/src/Sentinel.Api" -- seed ;;
  api)     dotnet run --project "$ROOT/src/Sentinel.Api" "$@" ;;
  worker)  dotnet run --project "$ROOT/src/Sentinel.Worker" "$@" ;;
  test)    dotnet test "$ROOT/Sentinel.sln" "$@" ;;
  *)       echo "usage: scripts/dev.sh up|down|reset|logs <service>|ps|wait|migrate|seed|api|worker|test" ;;
esac
