#!/usr/bin/env bash
# Prints the version a service reports at <url>: accepts {"version":"x",...} or a plain-text body.
set -euo pipefail
body="$(curl -fsS --max-time 3 "${1:?usage: version.sh <url>}")"
if [[ "$body" == "{"* ]]; then
  printf '%s' "$body" | sed -nE 's/.*"version"[[:space:]]*:[[:space:]]*"([^"]*)".*/\1/p'
else
  printf '%s' "$body" | tr -d '[:space:]'
fi
