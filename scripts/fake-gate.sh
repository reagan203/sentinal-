#!/usr/bin/env bash
# Fake Sentinel gate on :8080 (PL-12). Bash twin of scripts/fake-gate.ps1.
# Usage: scripts/fake-gate.sh up|pass|fail|reset|down
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
NAME=sentinel-fake-gate
IMAGE=wiremock/wiremock:3.13.1

start() {
  local dir="$ROOT/deploy/dev/fake-gate/$1"
  # Git Bash on Windows: give Docker a Windows path and stop MSYS rewriting the container path.
  if command -v cygpath >/dev/null 2>&1; then dir="$(cygpath -w "$dir")"; export MSYS_NO_PATHCONV=1; fi
  docker rm -f "$NAME" >/dev/null 2>&1 || true
  docker run -d --name "$NAME" -p 8080:8080 -v "$dir:/home/wiremock:ro" "$IMAGE" --disable-banner >/dev/null
  for _ in $(seq 1 30); do
    curl -fsS http://localhost:8080/__admin/health >/dev/null 2>&1 && { echo "Fake gate up on :8080 ($1)"; return; }
    sleep 1
  done
  echo "Fake gate did not become ready in 30 s" >&2; exit 1
}

case "${1:-pass}" in
  up|pass) start pass ;;
  fail)    start fail ;;
  reset)   curl -fsS -X POST http://localhost:8080/__admin/scenarios/reset >/dev/null; echo "Scenarios reset" ;;
  down)    docker rm -f "$NAME" >/dev/null; echo "Fake gate stopped" ;;
  *)       echo "usage: scripts/fake-gate.sh up|pass|fail|reset|down" >&2; exit 2 ;;
esac
