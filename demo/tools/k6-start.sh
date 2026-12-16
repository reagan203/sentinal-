#!/usr/bin/env bash
set -euo pipefail
# Starts the Sentinel demo load (load.js) in the background and records its PID (UI-14). Twin: k6-start.ps1.
# Runs "k6 run <absolute path of load.js>" so k6-stop.sh can find exactly this process.
# load.js reads BASE_URL, RPS, DURATION, SYNTHETIC and MODE from the environment. Extra arguments go to k6.
#
#   SENTINEL_K6_PID_FILE  default ${TMPDIR:-/tmp}/sentinel-demo-k6.pid (log: same path, .log)
#   SENTINEL_K6_BIN       k6 executable (default: k6 on PATH)

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"

# Git Bash on Windows: k6 is a Windows program, so let the PowerShell twin own it.
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    exec powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$here/k6-start.ps1")" "$@" ;;
esac

if [[ -z "${BASE_URL:-}" ]]; then
  echo "BASE_URL is required, e.g. http://localhost:5101 (staging) or http://localhost:5201 (production). Nothing was started." >&2
  exit 1
fi

load_js="$here/load.js"
pid_file="${SENTINEL_K6_PID_FILE:-${TMPDIR:-/tmp}/sentinel-demo-k6.pid}"
log_file="${pid_file%.pid}.log"
k6="${SENTINEL_K6_BIN:-k6}"

if ! command -v "$k6" >/dev/null 2>&1; then
  echo "k6 was not found ('$k6'). Install it (see README.md) or set SENTINEL_K6_BIN." >&2
  exit 1
fi

if [[ -f "$pid_file" ]]; then
  old_pid="$(tr -cd '0-9' < "$pid_file")"
  if [[ -n "$old_pid" ]] && ps -p "$old_pid" -o args= 2>/dev/null | grep -qF "$load_js"; then
    echo "Sentinel demo load is already running (PID $old_pid). Stop it first with k6-stop.sh." >&2
    exit 1
  fi
  rm -f "$pid_file"
fi

nohup "$k6" run "$load_js" "$@" >"$log_file" 2>&1 &
echo "$!" > "$pid_file"
echo "Started Sentinel demo load (PID $!) against $BASE_URL."
echo "Log: $log_file. Stop with ./k6-stop.sh"
