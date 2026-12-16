# Health checks and self-observability (PL-02, EXT)

Sentinel watches PaymentsApi, and it also watches itself. This is beyond the SRS (playbook "Expanded scope"), kept
small: health endpoints for compose and the demo-day readiness table, a handful of platform metrics with bounded
labels, and two provisioned Grafana dashboards.

| Piece | Where |
|---|---|
| Health checks + JSON writer | `src/Sentinel.Infrastructure/Observability/SentinelHealthChecks.cs` |
| Worker job-loop check, gauge refresher, probe | `src/Sentinel.Worker/WorkerHealth.cs` |
| OpenTelemetry setup (API and worker) | `src/Sentinel.Infrastructure/Observability/SelfTelemetry.cs` |
| `Sentinel.Platform` meter | `src/Sentinel.Infrastructure/Observability/PlatformMetrics.cs` |
| Dashboards | `deploy/grafana/dashboards/*.json`, provider in `deploy/grafana/provisioning/dashboards/` |

## Health endpoints

| Endpoint | API (:8080) | Worker (:8081, not published) |
|---|---|---|
| `/health/live` | 200 while the process runs; checks nothing | same |
| `/health/ready` | Postgres (required), Prometheus `/-/ready`, Collector `:13133`, GitHub installation token when Pipeline or Repository = Real | Postgres (required), job loop ticked recently (required), Docker ping when Sandbox = Real (required) |
| `/health` | unchanged SRS alias: `{"status":"ok"}` | none |

**Status codes.** Healthy and Degraded answer 200; Unhealthy answers 503. Only required checks can make a service
Unhealthy. Prometheus, the Collector and GitHub are Degraded when down, because Sentinel keeps working without them
(polling fallback, fakes, cached data) and a 503 would make compose restart a healthy API for someone else's outage.
Every check has a 3 s budget so the endpoint answers inside the 5 s compose healthcheck timeout.

**Response** (both endpoints, `application/json`):

```json
{"status":"Degraded","durationMs":12.4,"checks":[
  {"name":"postgres","status":"Healthy","durationMs":3.1,"description":"SELECT 1 ok"},
  {"name":"prometheus","status":"Degraded","durationMs":2001.0,"description":"prometheus:9090 unreachable"}]}
```

Descriptions never carry connection strings, tokens or exception messages, only a short reason or the exception
type name.

**Job loop.** `JobRunner` stamps a timestamp each time a slot claims (or tries to claim) a job and each time a
running job renews its lease. Ready means that stamp is younger than 10 s, or 1.5 heartbeat intervals when that is
longer (default heartbeat 20 s, so 30 s): when every slot is busy with a long sandbox run, the heartbeat is the only
tick. Before the startup gate passes (migrations not applied yet) the check reports "job loop not started".

**Compose.** `deploy/compose.sentinel.yml` probes `/health/ready` for both services with the app's own
`healthcheck` mode (chiseled images have no curl): `dotnet Sentinel.Api.dll healthcheck http://localhost:8080/health/ready`
and `dotnet Sentinel.Worker.dll healthcheck http://localhost:8081/health/ready`. The worker starts after the API is
healthy. Override the worker's listen address with `Sentinel__Worker__HealthUrls`.

```powershell
Invoke-RestMethod http://localhost:8080/health/ready | ConvertTo-Json -Depth 4
docker inspect --format '{{json .State.Health}}' sentinel-sentinel-worker-1
```

## Self-telemetry

Turned on by `OTEL_EXPORTER_OTLP_ENDPOINT` (compose sets `http://otel-collector:4318`); without it nothing is
exported, so tests and a plain `dotnet run` stay quiet.

- **Resource:** `service.name` = `sentinel-api` or `sentinel-worker`, `deployment.environment` = the Sentinel
  environment (`demo`, `development`, ...).
- **Traces:** ASP.NET Core (health endpoints filtered out), HttpClient, Npgsql, the `Sentinel.Worker` job spans.
  The Collector's `filter/drop-sentinel` drops `sentinel-*` spans and logs before they reach Sentinel's own ingest
  (PL-07 loop guard), so today they only matter if you add a tracing backend.
- **Metrics:** ASP.NET Core and HttpClient instruments plus the `Sentinel.Platform` meter, exported every 5 s over
  OTLP http/protobuf. The Collector's Prometheus exporter turns them into `sentinel_*` series with `service_name`
  and `deployment_environment` labels. **Logs stay local** (console).

### Sentinel.Platform meter

Bounded labels only (deep-end T10). Job kinds and event types are code constants; `PlatformMetrics.Bound` folds
anything else (an id, a free-text value, anything with digits or over 40 characters) into `other`. A unit test
listens to every instrument and fails on an undeclared label key or an id value.

| Prometheus series | Type | Label | Set by |
|---|---|---|---|
| `sentinel_jobs_queued` | gauge | none | `PlatformGaugeRefresher` (worker), every 15 s |
| `sentinel_incidents_open` | gauge | none | `PlatformGaugeRefresher` (worker), every 15 s |
| `sentinel_job_duration_seconds` | histogram | `kind` | `JobRunner` on completion |
| `sentinel_webhook_deliveries_total` | counter | `result`: accepted, duplicate, bad_signature | webhook controller (API) |
| `sentinel_sandbox_runs_total` | counter | `outcome`: Passed, Failed, Inconclusive | `DockerSandboxRunner` (worker) |
| `sentinel_gate_verdicts_total` | counter | `result`: Passed, Failed, ... | `DeploymentVerdicts` when a verdict is first stored |
| `sentinel_events_published_total` | counter | `type`: incident event type | `PersistingEventPublisher` |

The gauges read in-memory values. The observable callbacks never query the database (deep-end T11): the refresher
runs two `COUNT(*)` queries and stores the results.

## Dashboards

Grafana runs under the compose profile `observability` (anonymous viewer, port 3000). Both dashboards are
file-provisioned into the "Sentinel" folder and are read-only in the UI; edit the JSON in
`deploy/grafana/dashboards/` instead.

```powershell
docker compose -f docker-compose.dev.yml --env-file .env --profile observability up -d grafana
Start-Process http://localhost:3000/d/sentinel-platform
```

### Sentinel platform (`sentinel-platform`)

_Screenshot placeholder: docs/images/grafana-sentinel-platform.png_

| Panel | PromQL |
|---|---|
| Jobs queued | `sum(sentinel_jobs_queued)` |
| Open incidents | `sum(sentinel_incidents_open)` |
| API 5xx ratio (5m) | `sum(rate(http_server_request_duration_seconds_count{service_name="sentinel-api",http_response_status_code=~"5.."}[5m])) / clamp_min(sum(rate(http_server_request_duration_seconds_count{service_name="sentinel-api"}[5m])), 1e-9)` |
| Webhook bad signatures (1h) | `sum(increase(sentinel_webhook_deliveries_total{result="bad_signature"}[1h]))` |
| API request rate by route | `sum by (http_route) (rate(http_server_request_duration_seconds_count{service_name="sentinel-api"}[1m]))` |
| API p95 latency by route | `histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{service_name="sentinel-api"}[5m])))` |
| Job duration p95 by kind | `histogram_quantile(0.95, sum by (le, kind) (rate(sentinel_job_duration_seconds_bucket[5m])))` |
| Jobs completed per minute | `sum by (kind) (rate(sentinel_job_duration_seconds_count[1m])) * 60` |
| Webhook deliveries by result | `sum by (result) (rate(sentinel_webhook_deliveries_total[5m])) * 60` |
| Sandbox runs by outcome | `sum by (outcome) (increase(sentinel_sandbox_runs_total[15m]))` |
| Gate verdicts by result | `sum by (result) (increase(sentinel_gate_verdicts_total[15m]))` |
| Incident events by type | `sum by (type) (increase(sentinel_events_published_total[5m]))` |

### PaymentsApi golden signals (`payments-golden-signals`)

_Screenshot placeholder: docs/images/grafana-payments-golden-signals.png_

`$environment` is production, staging or both. The error-rate panel uses the same expression as Sentinel's detector
(`PromQlBuilder`, metric `error_rate`), so what the judges see on the dashboard is what fired the incident.

| Panel | PromQL (selector `S` = `service_name="payments-api",deployment_environment=~"$environment"`) |
|---|---|
| Request rate | `sum by (deployment_environment) (rate(http_server_request_duration_seconds_count{S}[1m]))` |
| Error rate (30 s) | `sum by (deployment_environment) (rate(http_server_request_duration_seconds_count{S,http_response_status_code=~"5.."}[30s])) / clamp_min(sum by (deployment_environment) (rate(http_server_request_duration_seconds_count{S}[30s])), 1e-9)` |
| p95 latency by version | `histogram_quantile(0.95, sum by (le, deployment_environment, service_version) (rate(http_server_request_duration_seconds_bucket{S}[1m])))` |
| DB pool saturation | `100 * sum by (deployment_environment) (db_pool_connections_in_use{S}) / clamp_min(sum by (deployment_environment) (db_pool_connections_max{S}), 1)` |
| Errors by route and status | `sum by (http_route, http_response_status_code) (rate(http_server_request_duration_seconds_count{S,http_response_status_code=~"[45].."}[1m]))` |
| In-flight requests | `sum by (deployment_environment) (http_server_active_requests{S})` |

## Tests

| Test | Id | What it pins |
|---|---|---|
| `HealthEndpointTests.Live_NoDependenciesChecked_200HealthyEmptyChecks` | PL-02 | live answers with Postgres unreachable; JSON shape |
| `HealthEndpointTests.Ready_AllDependenciesUp_200HealthyWithEachCheck` | PL-02 | WireMock Prometheus and Collector; every check listed |
| `HealthEndpointTests.Ready_PrometheusAndCollectorDown_200Degraded` | PL-02 | Degraded is still 200 |
| `HealthEndpointTests.Ready_PostgresDown_503Unhealthy_LegacyHealthStillOk` | PL-02 | required check gives 503; `/health` alias unchanged |
| `HealthEndpointTests.JobLoop_BeforeStart_Unhealthy_AfterStart_Healthy` | PL-02 | real `JobRunner` on a test database |
| `HealthEndpointTests.JobLoopAssess_SinceLastLoop_StatusByLimit` | PL-02 | 10 s floor, 1.5 x heartbeat |
| `PlatformMetricsTests.EveryInstrument_RecordsOnlyDeclaredLabelKeys_NoIdValues` | PL-02 | MeterListener over all seven instruments |
| `PlatformMetricsTests.Bound_Value_FoldsAnythingUnexpectedIntoOther` | PL-02 | ids and free text become `other` |

```powershell
dotnet test --project tests/Sentinel.IntegrationTests --filter-class "Sentinel.IntegrationTests.Health.HealthEndpointTests"
dotnet test --project tests/Sentinel.UnitTests --filter-class "Sentinel.UnitTests.Observability.PlatformMetricsTests"
```
