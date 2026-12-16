#!/usr/bin/env bash
# Fixed sandbox script (PL-17). Restores offline from the baked /nuget folder, builds, runs the tests and writes TRX
# files to /work/TestResults. The runner reads the exit code, the logs and the TRX files.
# Env: SANDBOX_PROJECT_DIR, the service's folder in the repository ("." for its root); the runner sets it.
# Optional env: SANDBOX_TEST_FILTER (a dotnet test filter; the runner only passes [A-Za-z0-9_.=~!&|()]).
set -euo pipefail

project="${SANDBOX_PROJECT_DIR:?the runner sets this to the service folder}"
cd "/work/$project"
shopt -s nullglob
solutions=(*.sln *.slnx)
if [ "${#solutions[@]}" -eq 0 ]; then
  echo "sandbox: no solution file in $project" >&2
  exit 2
fi
sln="${solutions[0]}"

echo "== sandbox: restore (offline) $sln"
dotnet restore "$sln" --locked-mode --configfile /sandbox/NuGet.Config -p:NuGetAudit=false

echo "== sandbox: build"
dotnet build "$sln" --no-restore -c Release -nodeReuse:false -p:UseSharedCompilation=false

echo "== sandbox: test"
filter=()
if [ -n "${SANDBOX_TEST_FILTER:-}" ]; then filter=(--filter "$SANDBOX_TEST_FILTER"); fi
mkdir -p /work/TestResults
if grep -qs 'Microsoft.Testing.Platform' global.json; then
  dotnet test --solution "$sln" --no-build -c Release --results-directory /work/TestResults --report-trx "${filter[@]}"
else
  dotnet test "$sln" --no-build -c Release --results-directory /work/TestResults --logger trx "${filter[@]}"
fi
