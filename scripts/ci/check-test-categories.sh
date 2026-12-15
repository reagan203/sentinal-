#!/usr/bin/env bash
set -euo pipefail
ROOT="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"
status=0
while IFS= read -r file; do
  if ! grep -q 'Trait("Category"' "$file"; then
    echo "::error file=$file::test file has no [Trait(\"Category\", ...)] so CI filters would skip it"
    status=1
  fi
done < <(grep -rlE --include='*.cs' '\[(Fact|Theory)' "$ROOT/tests" | grep -vE '/(bin|obj|fixtures)/')
[[ $status -eq 0 ]] && echo "check-test-categories: OK"
exit $status
