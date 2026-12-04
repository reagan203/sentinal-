# Telemetry pipeline (PL-07)

Owner: Dev 1. Code: `src/Sentinel.Api/Controllers/IngestController.cs`, `src/Sentinel.Api/Ingest/`,
`src/Sentinel.Infrastructure/Telemetry/`. Config: `deploy/otel-collector.yaml`, `deploy/prometheus.yml`.

## The chain

```text
PaymentsApi (OTel SDK) --OTLP 4317/4318--> otel-collector --metrics--> :8889 <--scrape 5 s-- Prometheus :9090
                                                 |
                                                 +--logs/traces, OTLP/HTTP JSON, gzip, Bearer COLLECTOR_TOKEN-->
                                                    sentinel-api :8080 /api/v1/ingest/otlp/{logs,traces}
                                                    --> binary COPY --> Postgres TelemetryLogs / TelemetrySpans
```

| Hop | Port | Notes |
| --- | --- | --- |
| App -> Collector | 4317 gRPC, 4318 HTTP | standard OTLP |
| Collector -> Prometheus | 8889 | Prometheus exporter; `resource_constant_labels` turns `service.name`, `deployment.environment`, `service.version` into labels (deep-end T2) |
| Prometheus | 9090 | `scrape_interval: 5s`, `evaluation_interval: 5s` (deep-end T1) |
| Collector -> API | 8080 | `otlphttp/sentinel`, `encoding: json`, gzip, retry + queue |
| Collector health | 13133 | `health_check` extension |

Metrics never touch Postgres. Logs and traces never touch Prometheus (ADR 0004).

Collector 0.166 gates off the old `resource_to_telemetry_conversion` option; `resource_constant_labels` is the
replacement and PL-T09 proves `http_server_request_duration_seconds_count{service_name="payments-api"}` and
`db_pool_connections_in_use{service_name="payments-api"}` exist.

## Ingest endpoints

- `POST /api/v1/ingest/otlp/logs`, `POST /api/v1/ingest/otlp/traces`.
- `application/json` only (OTLP/HTTP JSON); anything else is 415 problem+json. Malformed JSON is 400.
- gzip request bodies are decompressed (`UseRequestDecompression`); max body 8 MB.
- Auth: the `CollectorToken` scheme compares the bearer token with `Sentinel:Ingest:CollectorToken`
  (env `Sentinel__Ingest__CollectorToken`, at least 16 chars) using `CryptographicOperations.FixedTimeEquals`.
  Missing or wrong token: 401 problem+json. An empty setting closes ingest.
- Response: `{"partialSuccess":{}}`, or with `rejectedLogRecords` / `rejectedSpans` and `errorMessage` when some
  records could not be parsed (bad hex ids, missing timestamps). Good records in the same request are still stored.

Parsing (`OtlpJsonParser`): hex trace/span ids (32/16 chars, all-zero means absent), nanosecond timestamps as
strings or numbers, every AnyValue type (kvlist bodies stored as JSON), `severityText` falling back to the
`severityNumber` range, span `status.code` to Ok/Error/Unset, `DurationMs = end - start`. `service.name` and
`deployment.environment` (or `deployment.environment.name`) come from the resource, default `unknown`; other
resource attributes are kept under `attributes.resource`.

## What is redacted where (NFR-S3)

| Where | What |
| --- | --- |
| Collector `attributes/redact` | deletes `db.connection_string`, `http.request.header.authorization`, `http.request.header.cookie` |
| Collector `transform/redact` | log body: `Bearer <token>`, `password=` / `pwd=` |
| Collector `filter/drop-sentinel` | drops logs/spans whose `service.name` starts with `sentinel-` (no ingest feedback loop) |
| API `SecretRedactor` (defence in depth) | log body, span name and every string attribute: bearer tokens, Authorization headers, password/pwd/secret/api_key pairs, connection-string passwords, GitHub tokens (`ghp_`, `gho_`, `ghs_`, `ghu_`, `ghr_`, `github_pat_`), JWTs, private key blocks, Luhn-valid 13-19 digit card numbers |

Regexes are source-generated with a 100 ms timeout; a timeout masks the whole value rather than storing it.
The same `ISecretRedactor` will be used for prompts and logs in PL-19.

## Freshness budget (< 5 s, PL-T06)

Collector batch 2 s + HTTP + COPY (2,000 rows well under 200 ms) leaves time to spare. Telemetry queries (PL-08)
use a window that ends 10 s in the past so a half-written batch never looks like a traffic drop.

## Debugging

```powershell
.\scripts\dev.ps1 logs otel-collector          # exporter errors, 401s from the API
# Temporarily add `debug` to the logs pipeline exporters in deploy/otel-collector.yaml to print every record.
Start-Process http://localhost:9090/targets     # both scrape targets should be UP
curl.exe -s "http://localhost:9090/api/v1/query?query=up"
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "ServiceName","Severity",left("Body",60),"TraceId" from "TelemetryLogs" order by "Id" desc limit 5'
curl.exe -s -X POST http://localhost:4318/v1/logs -H "Content-Type: application/json" --data-binary "@fixtures/otlp/logs-sample.json"
```

The API must be reachable from the Collector container at `SENTINEL_INGEST_URL` (default
`http://host.docker.internal:8080`), and `COLLECTOR_TOKEN` must equal the API's `Sentinel__Ingest__CollectorToken`
(`scripts/dev.ps1 api` sets both from `.env`).

## Tests

| Id | Test |
| --- | --- |
| PL-T06 | `CollectorLog_ForwardedToApi_IsInPostgresWithinFiveSeconds`: real Collector image with the repo config, API on Kestrel exposed via `host.testcontainers.internal` |
| PL-T07 | `PostTraces_SampleFixture_StoresParentLinksAndDurations`: `fixtures/otlp/traces-sample.json` |
| PL-T08 | `SecretRedactorTests`: every pattern plus untouched normal text |
| PL-T09 | `OtlpMetrics_ThroughCollector_ArePromQueryableWithServiceNameLabel`: Collector + Prometheus on one network |
| (T10) | `MetricCardinalityTests`: no id-like metric tag names in `src` or `demo/PaymentsApi` |
| - | gzip, 401, 415 and 2,000-row COPY tests in `IngestApiTests` / `TelemetryWriterTests` |

```powershell
dotnet test tests/Sentinel.UnitTests --filter "Id=PL-T08"
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T06|Id=PL-T07|Id=PL-T09"
```
