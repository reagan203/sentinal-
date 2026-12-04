# Telemetry query (PL-08)

`PrometheusPostgresTelemetryQuery` is the real `ITelemetryQuery`. Metrics come from Prometheus. Logs and traces come
from the `TelemetryLogs` and `TelemetrySpans` tables that OTLP ingest writes (PL-07). Callers ask for logical metric
names (`MetricNames`) and never write PromQL. All PromQL is built in one place, `PromQlBuilder`, and pinned by PL-T19.

| File | Role |
|---|---|
| `src/Sentinel.Infrastructure/Telemetry/PromQlBuilder.cs` | Pure: logical name to PromQL, label escaping, step |
| `src/Sentinel.Infrastructure/Telemetry/PrometheusClient.cs` | Prometheus HTTP API (`query_range`, `query`), named HttpClient with the standard resilience handler |
| `src/Sentinel.Infrastructure/Telemetry/PrometheusPostgresTelemetryQuery.cs` | The adapter |
| `src/Sentinel.Infrastructure/Telemetry/TelemetryQueryRegistration.cs` | `AddSentinelTelemetryQuery` |

## Configuration

```json
"Sentinel": {
  "Adapters": { "Telemetry": "Real" },
  "Prometheus": { "BaseUrl": "http://localhost:9090", "DefaultEnvironment": "production" }
}
```

- `BaseUrl` must be an absolute URL. It is validated on start.
- `DefaultEnvironment` is applied when a caller does not name an environment. The contract method has no
  environment parameter, so set this per host. Leave it empty to sum all environments.
- `ServiceTelemetryQueries`, which backs the health endpoint, passes the environment explicitly through the
  overload `GetMetricSeriesAsync(service, metric, from, to, environment, ct)`.

Environment-variable form: `Sentinel__Adapters__Telemetry=Real`, `Sentinel__Prometheus__BaseUrl=http://localhost:9090`.

## Logical metrics

`{sel}` means `{service_name="<service>"}`, plus `,deployment_environment="<env>"` when an environment is given. Label
values are escaped (`\`, `"` and newline). `W` is the rate window: 30 s by default for detection, which is
`PromQlBuilder.DetectionWindow`; 1 m for charts, which is `ChartWindow`.

| Logical name | PromQL |
|---|---|
| `error_rate` | `sum(rate(http_server_request_duration_seconds_count{sel,http_response_status_code=~"5.."}[W])) / clamp_min(sum(rate(http_server_request_duration_seconds_count{sel}[W])), 1e-9)` |
| `request_rate` | `sum(rate(http_server_request_duration_seconds_count{sel}[W]))` |
| `request_count` | `sum(increase(http_server_request_duration_seconds_count{sel}[W]))` |
| `p95_latency_ms` | `1000 * histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket{sel}[W])))` |
| `pool_in_use` | `sum(db_pool_connections_in_use{sel})` |
| `pool_max` | `sum(db_pool_connections_max{sel})` |
| `pool_usage_pct` | `100 * sum(db_pool_connections_in_use{sel}) / clamp_min(sum(db_pool_connections_max{sel}), 1)` |
| `traffic_absent` | `absent_over_time(http_server_request_duration_seconds_count{sel}[1m])` |

An unknown name throws `ArgumentException`, and the message lists the valid names.

**By version (deep-end T7).**
- `PromQlBuilder.Build(..., byVersion: true)` groups by `service_version`. For p95 it uses `sum by (le, service_version)`.
- The adapter exposes this as `GetMetricSeriesByVersionAsync`. It returns a dictionary keyed by version, so Dev 2
  can compare the series before and after a deploy.

**Range queries.**
- Range queries use `step = max(5 s, window / 120)`, rounded up to whole seconds, so a chart has at most about
  120 points.
- Points come back in ascending order and inside `[from, to]`.
- NaN and Inf samples are dropped. For example, `histogram_quantile` returns NaN when there is no traffic.

## Saturated p95 (deep-end T3)

`histogram_quantile` never returns more than the highest finite bucket bound. When p95 equals that bound, the real
latency is **at least** that much. For every `p95_latency_ms` point at the top bound, the adapter:
1. reads the bucket bounds with `count by (le) (http_server_request_duration_seconds_bucket{sel})`;
2. adds the label `saturated="true"`.

**For Dev 2's prompts:** when a point carries `saturated=true`, say "p95 ≥ 10 s", not "p95 = 10 s".

## Absent traffic (deep-end T6)

`traffic_absent` returns 1 at steps where the service sent no request metric for a minute, and 0 otherwise. The
adapter fills the step grid with 0 where `absent_over_time` returned nothing.
- If the whole window is absent, you get only 1s. An unknown service looks the same as a silent one.
- Dev 2's "absent traffic" rule should use this.
- Do not use Prometheus's `up` metric for this. Prometheus scrapes the Collector, not the app, so `up` stays 1 while
  the app is dead.

## Logs and traces

**`SearchLogsAsync`**
- Filters on `ServiceName`, with `Timestamp` inside `[from, to]`.
- The text filter is `"BodyTsv" @@ websearch_to_tsquery('simple', @text) OR "Body" ILIKE '%' || @pattern || '%'`.
  `%`, `_` and `\` are escaped, so they match literally.
- It reads the newest `min(limit, 200)` rows and returns them in ascending order.
- It finds the real Npgsql message "connection pool has been exhausted" (T4).

**`GetSlowTracesAsync`**
- Uses root spans (`ParentSpanId IS NULL`) that started in the window.
- A `LATERAL` join picks the slowest child span. When a trace has no children, the root itself is used.
- Results are ordered by root duration, descending.

## Errors

| Situation | Result |
|---|---|
| Unknown service | Empty list. Never throws (CT-03). |
| Unknown metric | `ArgumentException` |
| Prometheus unreachable, timed out, 5xx or circuit open | `TelemetryUnavailableException`. The verifier then answers Inconclusive. |
| Postgres unreachable (transient Npgsql error, timeout, socket) | `TelemetryUnavailableException` |
| PromQL rejected (400/422) | `ArgumentException` with Prometheus's error text |

The resilience handler is tuned to fail fast: 5 s per attempt, 15 s total, and 2 retries.

## Freshness

Query windows that end **about 10 s in the past** (telemetry guide section 7), because ingest and scrape lag behind
real time. The health endpoint does this: `ServiceTelemetryQueries.Now` is `clock.UtcNow - 10 s` when Telemetry is
Real, and the end of the fixture window when it is Fake. `simulated` in the API response is `false` only for the
real adapter.

## Tests

| Id | Where | What |
|---|---|---|
| PL-T19 | `tests/Sentinel.UnitTests/Telemetry/PromQlBuilderTests.cs` (Unit) | Exact PromQL for error_rate and p95 over 5 m, environment filter, escaping, by-version, step, unknown names |
| PL-T18 | `tests/Sentinel.ContractTests/Telemetry/PrometheusPostgresTelemetryContractTests.cs` (Integration) | CT-01..CT-03 plus saturation, absent traffic, environment filter, by-version, LIKE escaping, Prometheus down |

**How PL-T18 seeds the data.** It uses **promtool backfill**, not remote write.
1. `PrometheusSeed` turns `fixtures/inc-1042/telemetry/metrics.json` into OpenMetrics samples at 5 s resolution:
   - the pool gauges as they are;
   - request counters integrated from `request_rate` and `error_rate`, labelled with status 200 and 500;
   - histogram buckets in which each tick's requests land in the smallest bucket that holds that tick's p95, or in
     `+Inf` above 10 s, which is what produces a saturated p95.
2. All timestamps are shifted so the series ends one minute ago.
3. The `prom/prometheus:v3.16.0` container's entrypoint runs
   `promtool tsdb create-blocks-from openmetrics /seed/metrics.om /prometheus` and then execs Prometheus.
4. Postgres gets `logs.json` and `spans.json` with the same shift, written through `TelemetryWriter`.

```powershell
dotnet test tests/Sentinel.UnitTests -- --filter-trait "Id=PL-T19"
dotnet test tests/Sentinel.ContractTests -- --filter-trait "Id=PL-T18"
```

## Live check

1. Run PaymentsApi under load (Dev 3's tools).
2. Set `$env:Sentinel__Adapters__Telemetry = "Real"` and start the API.
3. Run these:

```powershell
curl.exe -s "http://localhost:8080/api/v1/services/5e6d0a2b-0000-4000-8000-000000000101/health?environment=production" -H "Authorization: Bearer $token"
curl.exe -s "http://localhost:9090/api/v1/query?query=db_pool_connections_in_use"
```

The health response should show `"simulated": false`. The demo profile keeps Telemetry on Fake until this check passes.
