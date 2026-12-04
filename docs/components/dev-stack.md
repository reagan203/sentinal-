# Developer stack (J-06)

`docker-compose.dev.yml` runs the dependencies; Sentinel's API and worker run on the host with `dotnet run`.

| Service | Image (pinned) | Ports | Health |
| --- | --- | --- | --- |
| postgres | postgres:16-alpine | `${POSTGRES_PORT:-5432}`:5432 | `pg_isready` every 5 s |
| otel-collector | otel/opentelemetry-collector-contrib:0.166.0 | 4317 gRPC, 4318 HTTP, 8889 Prometheus exporter, 13133 health | polled from the host (image is distroless, no in-container probe) |
| prometheus | prom/prometheus:v3.16.0 | 9090 | `/-/ready` |
| grafana (profile `observability`) | grafana/grafana:13.3.2 | 3000 | none |

## Deep-end corrections in the config

- **T1**: `deploy/prometheus.yml` scrapes every 5 s (`scrape_interval` and `evaluation_interval`). The app side
  (PaymentsApi metric export every 5 s) is Dev 3's.
- **T2**: the Collector's Prometheus exporter promotes `service.name`, `deployment.environment` and
  `service.version` to labels. Collector 0.166 disables the old `resource_to_telemetry_conversion` behind a feature
  gate, so the config uses its replacement `resource_constant_labels` with an explicit, bounded list. Verified:
  a gauge sent to :4318 shows up as `db_pool_connections_in_use{service_name="payments-api",deployment_environment="production"}`.
- Logs and spans go to `${SENTINEL_INGEST_URL}/api/v1/ingest/otlp/{logs,traces}` as OTLP/HTTP JSON with
  `Authorization: Bearer ${COLLECTOR_TOKEN}`; Sentinel's own `sentinel-*` services are filtered out (no ingest loop).
- Redaction: `attributes/redact` deletes connection strings, Authorization and Cookie headers;
  `transform/redact` masks bearer tokens and `password=`/`pwd=` in log bodies. Sentinel redacts again before storage (PL-07).

## Commands

```powershell
.\scripts\dev.ps1 up; .\scripts\dev.ps1 wait
curl.exe -s http://localhost:13133
curl.exe -s http://localhost:9090/api/v1/targets | Select-String '"health":"up"'
Measure-Command { .\scripts\dev.ps1 reset; .\scripts\dev.ps1 wait }   # NFR-P8 budget
```

First `up` on a fresh machine pulled ~1 GB of images in about 9.5 minutes on this laptop's connection; later
`reset` runs take seconds. Pre-pull before the event (`docker compose -f docker-compose.dev.yml pull`).
