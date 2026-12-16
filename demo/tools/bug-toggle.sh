#!/usr/bin/env bash
set -euo pipefail
# Turns the PaymentsApi planted connection leak on or off (UI-14). PowerShell twin: bug-toggle.ps1.
#
#   BASE_URL              PaymentsApi base URL, required (no default)
#   PAYMENTS_ADMIN_TOKEN  required; must match the token PaymentsApi was started with (never printed)
#   PAYMENTS_LEAK_RATE    fraction of requests that leak when on, 0..1 (default 0.05)
#
# Exit codes: 0 success, 1 usage or configuration, 2 HTTP or connection failure, 3 verification mismatch.
# Turning the leak off stops new leaks only; leaked connections stay checked out until PaymentsApi restarts.

usage() { echo "Usage: bug-toggle.sh on|off" >&2; }

state="${1:-}"
case "$state" in
  on) enabled=true ;;
  off) enabled=false ;;
  *) usage; exit 1 ;;
esac

base_url="${BASE_URL:-}"
if [[ -z "${base_url// /}" ]]; then
  echo "BASE_URL is required, e.g. http://localhost:5101 (staging) or http://localhost:5201 (production). No request was sent." >&2
  exit 1
fi
while [[ "$base_url" == */ ]]; do base_url="${base_url%/}"; done
if [[ ! "$base_url" =~ ^https?://[^[:space:]/]+ ]]; then
  echo "BASE_URL must be an http(s) URL (got '$base_url')." >&2
  exit 1
fi

rate="${PAYMENTS_LEAK_RATE:-0.05}"
if [[ ! "$rate" =~ ^([0-9]+(\.[0-9]*)?|\.[0-9]+)$ ]] || ! awk -v r="$rate" 'BEGIN { exit !(r >= 0 && r <= 1) }'; then
  echo "PAYMENTS_LEAK_RATE must be a number from 0 to 1 (got '$rate')." >&2
  exit 1
fi

if [[ -z "${PAYMENTS_ADMIN_TOKEN:-}" ]]; then
  echo "PAYMENTS_ADMIN_TOKEN is not set. Set it to the token PaymentsApi was started with; no request was sent." >&2
  exit 1
fi

url="$base_url/admin/leak"
body="{\"enabled\":$enabled,\"rate\":$rate}"

# The token goes to curl through a private header file, so it never appears in the process list.
workdir="$(mktemp -d)"
trap 'rm -rf "$workdir"' EXIT
(umask 077; printf 'X-Admin-Token: %s\n' "$PAYMENTS_ADMIN_TOKEN" > "$workdir/headers")

set +e
status="$(curl -sS -o "$workdir/body" -w '%{http_code}' --max-time 10 -X PUT \
  -H "@$workdir/headers" -H 'Content-Type: application/json' --data "$body" "$url" 2>"$workdir/err")"
curl_exit=$?
set -e

if [[ $curl_exit -ne 0 || "$status" == "000" ]]; then
  echo "Could not reach PaymentsApi at $base_url (curl exit $curl_exit). Is it running?" >&2
  exit 2
fi

case "$status" in
  200) ;;
  401) echo "PaymentsApi rejected the admin token (401). Check PAYMENTS_ADMIN_TOKEN matches the running app." >&2; exit 2 ;;
  404) echo "PaymentsApi returned 404 for $url. The app has no PAYMENTS_ADMIN_TOKEN configured (admin endpoints are off), or BASE_URL points at the wrong service. The leak was NOT changed." >&2; exit 2 ;;
  400) echo "PaymentsApi rejected the request (400): the leak rate must be from 0 to 1." >&2; exit 2 ;;
  *) echo "Unexpected response from PaymentsApi: HTTP $status. The leak state is unknown." >&2; exit 2 ;;
esac

response="$(tr -d '[:space:]' < "$workdir/body")"
got_enabled="$(printf '%s' "$response" | grep -o '"enabled":\(true\|false\)' | head -n1 | cut -d: -f2 || true)"
got_rate="$(printf '%s' "$response" | grep -o '"rate":[-0-9.eE+]*' | head -n1 | cut -d: -f2 || true)"

if [[ "$got_enabled" != "$enabled" || -z "$got_rate" ]] ||
   ! awk -v a="$got_rate" -v b="$rate" 'BEGIN { d = a - b; if (d < 0) d = -d; exit !(d < 1e-9) }'; then
  echo "PaymentsApi answered 200 but reported a different setting: $response" >&2
  exit 3
fi

if [[ "$enabled" == true ]]; then
  echo "Leak ON at $base_url (rate $rate)."
else
  echo "Leak OFF at $base_url. New payments no longer leak, but connections already leaked stay checked out until PaymentsApi restarts."
fi
