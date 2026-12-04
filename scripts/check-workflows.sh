#!/usr/bin/env bash
# Deep-end S6 guard (PL-13), run by backend-ci: no pull_request-triggered workflow may run on the self-hosted
# runner unless the job is limited to same-repository PRs with:
#   if: github.event.pull_request.head.repo.full_name == github.repository
# Heuristic on purpose (no YAML parser on the runner): a workflow with a pull_request/pull_request_target trigger
# and any "runs-on" line naming self-hosted must contain that guard once per self-hosted job.
set -euo pipefail

DIR="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/.github/workflows}"
GUARD='github.event.pull_request.head.repo.full_name == github.repository'
status=0
shopt -s nullglob
for wf in "$DIR"/*.yml "$DIR"/*.yaml; do
  grep -Eq '^[[:space:]]*(on:.*pull_request|pull_request(_target)?:|-[[:space:]]*pull_request(_target)?[[:space:]]*$)' "$wf" || continue
  hosted="$(grep -Ec '^[[:space:]]*runs-on:.*self-hosted' "$wf" || true)"
  [[ "$hosted" -gt 0 ]] || continue
  guards="$(grep -Fc "$GUARD" "$wf" || true)"
  if [[ "$guards" -lt "$hosted" ]]; then
    echo "::error file=$wf::$hosted self-hosted job(s) in a pull_request workflow but only $guards same-repo guard(s) (deep-end S6)"
    status=1
  fi
done
[[ $status -eq 0 ]] && echo "check-workflows: OK (no unguarded self-hosted pull_request jobs)"
exit $status
