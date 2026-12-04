# Day 1 handover: Dev 1 (Platform & DevOps)

Date: 4 Dec 2026. Branch state: everything below is squash-merged into local `main`, one commit per task. **Nothing
has been pushed yet.** GitHub access from this machine is not set up; see [manual-steps.md](manual-steps.md) §1.

| Commit | Task |
|---|---|
| `e01f042`, `cc46946` | J-01 skeleton, solution, build props, PR template, health endpoints |
| `b127706` | J-02 contracts (platform half), IJobScheduler, adapter options |
| `bf99823` | J-03 openapi.yaml (42 routes), events.schema.json |
| `f18c0e5` | J-04 INC-1042 fixture, OTLP samples, deployments |
| `cd2ecbe` | J-05 fakes, adapter switch, contract test base classes |
| `af4d20d` | J-06 dev compose stack, Collector and Prometheus config, dev scripts |
| `04e59ae` | PL-01 backend CI workflow |
| `7d97485` | PL-03 EF Core schema, run-once migrations, append-only evidence trigger |
| `21f6262` | PL-04 EF incident store with xmin concurrency |
| `cddb923` | PL-07 OTLP log and trace ingest with secret redaction |
| `a3798db` | PL-09 persisted incident events (outbox + sequence) and SignalR hub |
| `476f079` | PL-05 read API, seed command, live OpenAPI contract test |
| `714612b` | PL-06 JWT login, roles, pipeline token scheme |
| `b66c5f2` | PL-08 Prometheus and Postgres telemetry query |
| `0a95434` | PL-10 Postgres job queue and worker host |

**Skipped: PL-11** (GitHub App and real IRepositoryReader). It needs a GitHub App created in your account first.
Click path: [manual-steps.md](manual-steps.md) §7. `Repository` stays on Fake (`SnapshotRepositoryReader`), and
CT-04/CT-05 run on the fake only. PL-T22/PL-T23 are not written.

## Real vs fake

Adapters switch with `Sentinel:Adapters:<Name>` = `Fake` | `Real`. Environment form: `Sentinel__Adapters__Store=Real`.

| Adapter | Real implementation | Contract tests on real | Default (`appsettings.json`) | Demo (`appsettings.Demo.json`) |
|---|---|---|---|---|
| Store (`IIncidentStore`) | `EfIncidentStore` (PL-04) | CT-08 ✔ | Fake | **Real** |
| Events (`IEventPublisher`) | `PersistingEventPublisher` + LISTEN/NOTIFY → SignalR (PL-09) | CT-10 ✔ | Fake | **Real** |
| Telemetry (`ITelemetryQuery`) | `PrometheusPostgresTelemetryQuery` (PL-08) | CT-01..03 ✔ (PL-T18) | Fake | Fake* |
| Repository (`IRepositoryReader`) | none, PL-11 skipped | fake only | Fake | Fake |
| Workspace / Sandbox | none (PL-17, Day 2) | fake only | Fake | Fake |
| Pipeline (`IPipelineGateway`) | none (PL-14, Day 2) | fake only | Fake | Fake |
| Llm / Orchestrator / Verifier | Dev 2 | CT-11/12 skipped (Dev 2 TODO) | Fake | Fake |

\* Telemetry=Real passes its contract tests against real Prometheus and Postgres, seeded by promtool backfill. The
demo profile stays on Fake until the live check runs with PaymentsApi under load (Dev 3's PaymentsApi and k6). To
flip it: `Sentinel__Adapters__Telemetry=Real`. Health then reports `"simulated": false`.

### Real (no switch)

**API and auth**
- Read API under `/api/v1`, with ProblemDetails, FluentValidation and paging. Scalar UI at `/scalar` in Development.
- JWT login and roles (Approver, Viewer). Write endpoints are Approver-only.
- The pipeline token and collector token schemes exist.

**Telemetry and real-time**
- OTLP/HTTP JSON ingest at `/api/v1/ingest/otlp/{logs,traces}`, with secret redaction and binary COPY into Postgres.
- SignalR hub at `/hubs/incidents`.

**Database**
- `Sentinel.Api migrate` runs once under an advisory lock. `Sentinel.Api seed` is idempotent; users are created
  only if `SENTINEL_SEED_PASSWORD` is set.

**Worker** (`Sentinel.Worker`)
- Postgres job queue: leases, fencing tokens, durable timers, retries leading to Dead, traceparent continuation.
- Telemetry pruning (6 h retention).
- The startup gate waits for migrations.

### Still fake or placeholder

- **Orchestrator.** The worker's `incident.run` calls `IOrchestrator`. `PlaceholderOrchestrator` only logs the call
  until Dev 2 registers the real one (AI-02).
- **DevReplay.** `POST /api/v1/dev/replay/INC-1042` (Development only) replays the fixture events through the real
  publisher, so Dev 3 can build against real SignalR traffic.
- **Dev jobs.** `POST /api/v1/dev/jobs` (Development only) enqueues any job.
- **CT-14 pending routes.** The live OpenAPI document matches contracts/openapi.yaml except 13 routes listed in
  `tests/Sentinel.ContractTests/ct14-pending.json`: PL-18 (8), PL-16 (4), PL-15 (1).

## Notes for Dev 2 and Dev 3

1. **Reload after publishing.** Publishing an event updates `Incidents.LastSequence`, which changes the incident's
   `xmin`. After `IEventPublisher.PublishAsync`, reload the incident (`IIncidentStore.GetAsync`) before
   `SaveAsync`, or you get a `ConcurrencyException`. Details: docs/components/realtime.md.
2. **Timers.** Schedule durable timers with `IJobScheduler.EnqueueAsync(JobKinds.IncidentRun, incidentId, payload,
   notBefore)` from inside the running job. It becomes a continuation that is inserted when the current job
   completes. Never use `Task.Delay`. See docs/components/worker.md.
3. **Saturated p95.** A p95 point labelled `saturated=true` means "at least this value" (deep-end T3). Word prompts
   that way.
4. **Environment filter.** `ITelemetryQuery` has no environment parameter. The real adapter uses
   `Sentinel:Prometheus:DefaultEnvironment` (Demo: `production`). For per-environment queries use
   `PrometheusPostgresTelemetryQuery.GetMetricSeriesAsync(..., environment, ct)`. Adding the parameter to the
   contract is a shared change for all three developers to decide.
5. **Fixture URLs (shared change).** The PR URLs in `fixtures/inc-1042/events.json` now use
   `https://github.com/example-org/sentinel-demo/`. They were `<owner>/<repo>` placeholders, which are not valid URIs
   under events.schema.json.
6. **Pinned packages (shared change).** `Directory.Packages.props` pins Humanizer 3.0.10, because WireMock and
   JsonSchema.Net conflict. Verify.XunitV3 is left out: v33 needs a sponsorship or licence declaration, and that is
   Dev 2's decision.

## Tests

Full run on main at `0a95434` (`dotnet build -warnaserror`: 0 warnings, 0 errors):

| Project | Total | Passed | Skipped | Failed |
|---|---|---|---|---|
| Sentinel.UnitTests | 49 | 49 | 0 | 0 |
| Sentinel.ContractTests | 57 | 55 | 2 | 0 |
| Sentinel.IntegrationTests | 48 | 48 | 0 | 0 |
| Sentinel.AgentTests (Dev 2) | 0 | 0 | 0 | 0 |
| **All** | **154** | **152** | **2** | **0** |

- **Skipped:** CT-11 and CT-12, Dev 2's TODO contract bodies.
- **Day-1 ids covered and green:** CT-01..CT-10, CT-13, CT-14, and PL-T01..PL-T21.
- **Not written:** PL-T22 and PL-T23 (PL-11).
- Integration tests need Docker Desktop running. They start postgres:16-alpine, prom/prometheus:v3.16.0 and
  otel/opentelemetry-collector-contrib:0.166.0 through Testcontainers.

```powershell
dotnet build -warnaserror
dotnet test
dotnet test tests/Sentinel.IntegrationTests -- --filter-trait "Id=PL-T20"
```

## Start the stack

```powershell
Copy-Item .env.example .env          # once; set POSTGRES_PORT=55432 if 5432 is taken (it is on this laptop)
.\scripts\dev.ps1 up                 # postgres, otel-collector, prometheus (grafana optional)
.\scripts\dev.ps1 wait
.\scripts\dev.ps1 migrate
.\scripts\dev.ps1 seed                # users only if SENTINEL_SEED_PASSWORD is set (.env)
.\scripts\dev.ps1 api                # http://localhost:8080, Scalar at /scalar
.\scripts\dev.ps1 worker             # job runner
.\scripts\kill-worker-test.ps1       # PL-10 crash demo
```

The API reads `SENTINEL_JWT_KEY` (at least 32 bytes), `SENTINEL_PIPELINE_TOKEN`, `COLLECTOR_TOKEN` and
`SENTINEL_SEED_PASSWORD` from `.env`. `.env.example` has dev values; change them before the repo goes public if
you reuse them anywhere shared.

## Known issues

- Ports 5432 and 5433 are used by local Windows Postgres services, so the dev compose Postgres runs on 55432
  (`POSTGRES_PORT`).
- The k6 load tool is not installed (manual-steps §9). Node is v26; the repo targets 22. Dev 3's tooling has not
  complained yet.
- The worker exports no OpenTelemetry yet (EXT). Its `Sentinel.Worker` ActivitySource is ready for it.
- Not done (EXT): job wake-up via LISTEN/NOTIFY (the worker polls every 1 s) and the `system.heartbeat` job.

## Tomorrow (Day 2)

1. Do the manual steps first: push access, the repo going public, branch protection, the GitHub App, environments,
   and the WSL runner.
2. Then PL-11 (needs the App), followed by PL-13 → PL-12 → PL-17 → PL-14 → PL-15 → PL-16 → PL-18 → PL-19 → PL-20.
3. Flip Telemetry to Real in the Demo profile once the live PaymentsApi check passes.
