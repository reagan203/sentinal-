# Sentinel: rules for Claude Code in this repo

Sentinel is an autonomous AI SRE built in 48 hours by 3 developers. It detects a production symptom from telemetry,
investigates, finds the root cause in telemetry and code, generates a fix, tests it in a sandbox, opens a PR,
deploys staging then production through GitHub Actions with human approval, and verifies recovery.
The source of truth is docs/srs/ (SRS v1.0, features guide, telemetry guide) plus the two deep-end PDFs
in docs/srs/ (plan corrections T1..R4, which override the SRS where they disagree). Read the relevant section
before changing code.

## Authorship (strict)
- Never add Co-Authored-By trailers, "Generated with" lines, session links or any AI attribution to commits,
  PR titles, PR bodies, code comments or docs.
- Commit message format: "<TASK-ID>: <imperative summary>", e.g. "PL-07: add OTLP log ingest".
- Only commit when asked. Never push to main. Never force-push.

## Environment
- Windows 11 + PowerShell for commands you show the user. Docker Desktop (WSL2 engine). .NET 10 SDK, Node 22.
- Shell scripts (*.sh) must use LF endings and start with #!/usr/bin/env bash and set -euo pipefail.
- For every .sh tool the user runs locally, also provide a .ps1 equivalent.

## Layout and ownership (folder = owner)
- src/Sentinel.Contracts, src/Sentinel.Domain, fixtures/, contracts/, docs/srs: SHARED. Do not change without
  saying so explicitly in your summary; these need a PR approved by all three developers.
- src/Sentinel.Api, src/Sentinel.Infrastructure, src/Sentinel.Worker, deploy/, .github/workflows (except
  frontend-ci.yml), scripts/: Dev 1 (Platform & DevOps). This is the user's area.
- src/Sentinel.Application, src/Sentinel.Agents, tests/Sentinel.AgentTests: Dev 2. Do not edit.
- frontend/sentinel-web, demo/PaymentsApi, demo/tools, .github/workflows/frontend-ci.yml: Dev 3. Do not edit.

## .NET conventions
- Central package management: versions only in Directory.Packages.props. Directory.Build.props sets
  net10.0, Nullable enable, ImplicitUsings enable, TreatWarningsAsErrors true, LangVersion latest.
- ASP.NET Core controllers (not minimal APIs) under /api/v1. All errors are application/problem+json
  (ProblemDetails). Validation with FluentValidation. Lists take page and pageSize (max 100).
- Configuration via IOptions with ValidateOnStart. Secrets only from environment variables or user-secrets,
  never appsettings*.json in git.
- Adapters are swapped by config: Sentinel:Adapters:<Name> = Fake | Real. Real implementations must pass the
  same contract tests as their fakes (tests/Sentinel.ContractTests).
- Use IClock, never DateTime.UtcNow, in anything testable.
- Logging: structured ILogger messages, no secrets, no request bodies.

## Tests
- xUnit v3 + Shouldly. Integration tests use Testcontainers (Postgres 16) and WebApplicationFactory.
  WireMock.Net for GitHub and Prometheus HTTP.
- Test name: Method_Condition_Expected. Every SRS test carries [Trait("Id","PL-T12")] and its category
  [Trait("Category","Integration")].
- A task is done only when dotnet build is warning-free and its listed tests pass.

## Runtime ports (docker compose)
sentinel-api 8080 | sentinel-web 5173 | postgres 5432 | prometheus 9090 | otel-collector 4317/4318 (8889 metrics)
payments staging 5101 | payments production 5201 | grafana 3000 (optional)

## Non-negotiable design rules
- The LLM never decides the next step, runs shell commands or touches production. Control flow is C#.
- Save state first, then publish events. IncidentEvents is written in the same transaction as the state.
- Per-incident gap-free sequence via Incidents.LastSequence (UPDATE ... RETURNING), never a Postgres SEQUENCE.
- Evidence is append-only (database trigger).
- External side effects (PRs, workflow dispatch) are idempotent.
- Timers are jobs with NotBefore, never Task.Delay for long waits.
- Sandbox: no internet, non-root, read-only root fs, no Docker socket inside, 1 GB / 2 CPU / 180 s.
- Bounded metric labels only (route template, status code, environment). Never ids in labels.

## When you finish a task
Summarise: files changed, how to run it (PowerShell), tests added with their ids, anything left as a fake,
and any change to shared folders.
