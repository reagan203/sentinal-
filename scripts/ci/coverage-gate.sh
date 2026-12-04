#!/usr/bin/env bash
# NFR-M1 coverage gate: line coverage >= threshold on Sentinel.Application and Sentinel.Agents.
# usage: coverage-gate.sh <Cobertura.xml> [threshold-percent=70] ; COVERAGE_ENFORCE=true makes it fail.
set -euo pipefail

report="${1:?path to merged Cobertura.xml}"
threshold="${2:-70}"
enforce="${COVERAGE_ENFORCE:-false}"
failed=0

for pkg in Sentinel.Application Sentinel.Agents; do
  rate=$(grep -o "<package name=\"${pkg}\" line-rate=\"[0-9.]*\"" "$report" | grep -o 'line-rate="[0-9.]*"' | grep -o '[0-9.]*' || true)
  if [ -z "$rate" ]; then
    pct="0.0"
    note="(no coverable code yet)"
  else
    pct=$(awk -v r="$rate" 'BEGIN { printf "%.1f", r * 100 }')
    note=""
  fi
  if awk -v p="$pct" -v t="$threshold" 'BEGIN { exit !(p < t) }'; then
    echo "::warning title=Coverage::${pkg} line coverage ${pct}% is below ${threshold}% ${note}"
    failed=1
  else
    echo "${pkg} line coverage ${pct}% (>= ${threshold}%)"
  fi
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    echo "| ${pkg} | ${pct}% | ${threshold}% |" >> "$GITHUB_STEP_SUMMARY"
  fi
done

if [ "$failed" -eq 1 ] && [ "$enforce" = "true" ]; then
  echo "::error title=Coverage gate::NFR-M1 coverage threshold not met (COVERAGE_ENFORCE=true)"
  exit 1
fi
exit 0
