# Adapters and fakes (J-05)

Every cross-boundary dependency is an interface in `Sentinel.Contracts` with a fake registered at C0. The real
implementation replaces it by configuration only after it passes the same contract tests (SRS 13.3).

## The switch

`Sentinel:Adapters:<Name>` = `Fake` | `Real`, read by `services.AddSentinelAdapters(configuration)`
(`src/Sentinel.Infrastructure/DependencyInjection.cs`). Defaults are `Fake` in `appsettings.json` and
`appsettings.Demo.json`. Environment variable form: `Sentinel__Adapters__Store=Real`.

| Name | Contract | Fake | Real (task) |
| --- | --- | --- | --- |
| Telemetry | ITelemetryQuery | FixtureTelemetryQuery (`fixtures/inc-1042/telemetry`) | PL-08 |
| Repository | IRepositoryReader | SnapshotRepositoryReader (`fixtures/inc-1042/repo`) | PL-11 |
| Workspace | IPatchWorkspace | TempDirWorkspace (temp dir + `git apply`) | PL-17 |
| Sandbox | ISandboxRunner | ScriptedSandboxRunner (diff with `await using var conn` passes) | PL-17 |
| Pipeline | IPipelineGateway | SimulatedPipelineGateway (PR #57, timed stages on IClock); the worker simulates CI, merge and deployments (`SimulatedDeliveryHandler`) | PL-14 |
| Store | IIncidentStore | InMemoryIncidentStore | PL-04 |
| Events | IEventPublisher | RecordingEventPublisher | PL-09 |

`IClock` is `SystemClock` in the app; tests use `ManualClock.Advance(...)`. `ConfigurableVerifier` (CT-13) is a
stand-in for Dev 2's verifier fake. Fixture location: `Sentinel:Fixtures:Path`, or found by searching upwards
for `fixtures/inc-1042`.

## Contract tests

Each contract lives in an abstract base class in `tests/Sentinel.ContractTests/Contracts` (e.g.
`IncidentStoreContract`). The fake has a subclass in `tests/Sentinel.ContractTests/Fakes`; the real adapter adds
one more subclass, so the same test bodies prove both behave identically.

| Id | Base class | Checks |
| --- | --- | --- |
| CT-01..03 | TelemetryQueryContract | window + ascending; text search, 200 cap; unknown service empty |
| CT-04, CT-05 | RepositoryReaderContract | file + blob sha, missing null; commits newest first |
| CT-06 | SandboxRunnerContract | outcome + logs + duration; failing tests are a result |
| CT-07 | PipelineGatewayContract | PR number + url, idempotent per branch; status walk |
| CT-08, CT-09 | IncidentStoreContract | round trip, evidence immutable, unknown evidence rejected; stale write throws |
| CT-10 | EventPublisherContract | per-incident gap-free sequence; 50 parallel; 16 KB cap |
| CT-11, CT-12 | placeholders | Dev 2 (AI-01, AI-02) |
| CT-13 | DeploymentVerifierContract | Pending until the 60 s window elapses |
| CT-14 | OpenApiRouteTests | 42 routes in the spec (live diff in PL-05) |

```powershell
dotnet test --filter Category=Contract
```
