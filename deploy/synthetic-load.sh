#!/usr/bin/env bash
# Synthetic load for staging verification (deep-end T8). Uses Dev 3's k6 script when k6 is installed, else a
# curl loop. Every request carries X-Synthetic: true so dashboards can tell it apart.
# Usage: synthetic-load.sh <base-url> [rps=20] [seconds=70]
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BASE="${1:?usage: synthetic-load.sh <base-url> [rps] [seconds]}"
RPS="${2:-20}"
DURATION="${3:-70}"
SCRIPT="$ROOT/demo/tools/load.js"

if command -v k6 >/dev/null 2>&1 && [[ -f "$SCRIPT" ]]; then
  exec k6 run --quiet -e BASE_URL="$BASE" -e RPS="$RPS" -e DURATION="${DURATION}s" -e SYNTHETIC=true "$SCRIPT"
fi

echo "synthetic-load: k6 or $SCRIPT missing; using curl at ${RPS} rps for ${DURATION}s against $BASE" >&2
end=$((SECONDS + DURATION))
while (( SECONDS < end )); do
  for _ in $(seq 1 "$RPS"); do
    curl -s -o /dev/null --max-time 5 -H 'X-Synthetic: true' -H 'Content-Type: application/json' \
      -d '{"amount":10.00,"currency":"EUR"}' "$BASE/payments" &
  done
  sleep 1
done
wait
