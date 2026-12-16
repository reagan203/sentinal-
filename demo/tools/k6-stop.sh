#!/usr/bin/env bash
set -euo pipefail
# Stops the Sentinel demo load and nothing else (UI-14). Twin: k6-stop.ps1.
# Stops only k6 processes whose arguments contain the absolute path of this folder's load.js
# (how k6-start.sh launches it). Other k6 runs are never touched. Exits 0 when nothing is running.

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"

# Git Bash on Windows cannot see Windows k6 processes; delegate unless a test forces the POSIX path.
if [[ "${SENTINEL_K6_STOP_POSIX:-}" != "1" ]]; then
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*)
      exec powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$here/k6-stop.ps1")" ;;
  esac
fi

load_js="$here/load.js"
pid_file="${SENTINEL_K6_PID_FILE:-${TMPDIR:-/tmp}/sentinel-demo-k6.pid}"

targets=()
while read -r pid comm args; do
  [[ "$pid" =~ ^[0-9]+$ ]] || continue
  [[ "$(basename "$comm")" == "k6" ]] || continue
  [[ "$args" == *"$load_js"* ]] || continue
  targets+=("$pid")
done < <(ps -eo pid=,comm=,args=)

stopped=0
for pid in "${targets[@]+"${targets[@]}"}"; do
  kill -TERM "$pid" 2>/dev/null || continue
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    kill -0 "$pid" 2>/dev/null || break
    sleep 0.5
  done
  kill -0 "$pid" 2>/dev/null && kill -KILL "$pid" 2>/dev/null || true
  echo "Stopped Sentinel demo load (k6 PID $pid)."
  stopped=$((stopped + 1))
done

rm -f "$pid_file"
if [[ $stopped -eq 0 ]]; then
  echo "No Sentinel demo load is running."
fi
