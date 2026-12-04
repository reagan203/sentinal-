# Backend CI (PL-01)

Workflow: `.github/workflows/backend-ci.yml`, runs on pull requests to `main`, pushes to `main` (backend paths only)
and on demand. Always on GitHub-hosted `ubuntu-latest`; PR code never touches the self-hosted runner (deep-end S6).

| Job | Purpose | Required check |
| --- | --- | --- |
| `build-test` | restore (locked), build `-warnaserror`, three test steps, coverage | **`backend-ci / build-test`** |
| `openapi-lint` | Spectral on `contracts/openapi.yaml` (fails on warnings), ajv compile of `events.schema.json` | optional |
| `secrets-scan` | gitleaks on pull requests | optional |

## build-test steps

1. `dotnet tool restore` + `dotnet restore --locked-mode` (lock files are committed; a package change without its
   lock file update fails here).
2. `dotnet build -c Release -warnaserror`.
3. Tests, split so a red X says whose tests failed:
   - Unit + Contract: `--filter "Category=Unit|Category=Contract"` (fakes and spec checks; < 1 s each)
   - Integration: `--filter "Category=Integration"` (Testcontainers Postgres/Collector/Prometheus; Docker is
     preinstalled on ubuntu-latest)
   - Agent: `--filter "Category=Agent"` (Dev 2, replay only, no API keys)
4. Coverage: Microsoft.Testing.Platform code coverage (Cobertura) per step, merged by ReportGenerator into
   `TestResults/coverage`, summary appended to the job summary.
5. Coverage gate (NFR-M1): `scripts/ci/coverage-gate.sh` reads the merged Cobertura and checks >= 70% line coverage
   on `Sentinel.Application` and `Sentinel.Agents`. Repository variable `COVERAGE_ENFORCE` (default `false`) turns
   the warning into a failure; flip it to `true` at checkpoint C3.
6. `TestResults/` (TRX + coverage) is uploaded as the `backend-test-results` artifact for 7 days, even on failure.

## Test runner notes

The repo opts into Microsoft.Testing.Platform (`global.json` → `"test": {"runner": "Microsoft.Testing.Platform"}`),
which xunit.v3 4.x requires with the .NET 10 SDK. Consequences:

- `dotnet test --filter "Id=PL-T01|Id=PL-T02"` (VSTest filter syntax) still works.
- TRX: `--report-xunit-trx`; coverage: `--coverage --coverage-output-format cobertura` (coverlet does not work under MTP).
- A filtered solution-wide run leaves some test projects with zero tests; `tests/Directory.Build.props` passes
  `--ignore-exit-code 8` so that is not a failure.

## Run the same steps locally (PowerShell)

```powershell
dotnet tool restore
dotnet restore Sentinel.sln --locked-mode
dotnet build Sentinel.sln --no-restore -c Release -warnaserror
dotnet test --no-build -c Release --filter "Category=Unit|Category=Contract" --results-directory TestResults/unit-contract --report-xunit-trx --coverage --coverage-output-format cobertura
dotnet test --no-build -c Release --filter "Category=Integration" --results-directory TestResults/integration --report-xunit-trx --coverage --coverage-output-format cobertura
dotnet reportgenerator "-reports:TestResults/*/*.cobertura.xml" "-targetdir:TestResults/coverage" "-reporttypes:Html;Cobertura"
npx @stoplight/spectral-cli lint contracts/openapi.yaml --fail-severity=warn
```

## Reading a failure

- **Restore** red: a `packages.lock.json` is stale; run `dotnet restore` locally and commit the lock files.
- **Build** red: a warning became an error; the log line names the file and rule.
- **Unit + Contract** red: a fake or a real adapter broke a contract (CT-xx id in the test name trait), or the spec.
- **Integration** red: open the `backend-test-results` artifact, TRX shows the failing PL-Txx. Docker pull
  failures show as container start timeouts; re-run the job.
- **Coverage gate** red only when `COVERAGE_ENFORCE=true`.

## Branch protection

Apply after this workflow has run once so the check name exists; see `docs/handover/manual-steps.md`.
