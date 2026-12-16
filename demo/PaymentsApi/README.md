# PaymentsApi (UI-07)

The demo service Sentinel monitors. It accepts payments, stores them in PostgreSQL, and sends metrics, traces and
logs through OpenTelemetry. It has one planted bug, a database connection leak, which can be switched on to start
incident INC-1042. Owner: Dev 3.

## The fixture code must not change

`src/Services/PaymentProcessor.cs` and `src/Services/Models.cs` are byte-for-byte copies of
`fixtures/inc-1042/repo/files/demo/PaymentsApi/src/Services/`. Sentinel's investigation cites them and its fix
(`fixtures/inc-1042/repo/expected-fix.diff`) is a patch against them. Everything else (telemetry, validation, the
bug toggle) lives around them.

## Endpoints

| Method and path | Purpose |
| --- | --- |
| `POST /payments` | Body `{ "amount": 25.00, "currency": "USD" }`. 201 with `{ id, status: "Accepted" }`. 400 problem+json when the amount is not above 0 (at most 2 decimals, up to 1,000,000) or the currency is not EUR, GBP, KES or USD. 500 problem+json when the payment cannot be saved. |
| `GET /health` | 200 `{ status: "Healthy", database: "Up", version }`, or 503 when the database is unreachable. Uses its own 2-connection pool, so it still answers while the payments pool is exhausted. |
| `GET /version` | `{ version, commit }`. |
| `GET` / `PUT /admin/leak` | The live bug toggle, `{ enabled, rate }`. Off unless `PAYMENTS_ADMIN_TOKEN` is set; then the `X-Admin-Token` header must match. |

`/health`, `/version` and `/admin` are left out of the HTTP metrics and traces, so probes don't dilute the error rate.

## Configuration

| Variable | Default | Meaning |
| --- | --- | --- |
| `ConnectionStrings__Payments` | (required) | Npgsql connection string. The pool keeps Npgsql's defaults (100 connections, 15 s wait) unless set here. |
| `PAYMENTS_LEAK_CONNECTIONS` | `false` | Turns the bug on at start-up. |
| `PAYMENTS_LEAK_RATE` | `0.05` | Share of payments that leak while the bug is on. At 20 requests a second, 0.05 empties the pool in about 100 s, a climb you can watch rather than a cliff (deep-end T12). |
| `PAYMENTS_ADMIN_TOKEN` | (unset) | Enables `/admin/leak`. |
| `PAYMENTS_STARTUP_DB_WAIT_SECONDS` | `30` | How long start-up retries creating the table. |
| `APP_VERSION`, `APP_COMMIT` | `version.txt`, none | Reported by `/version` and as `service.version`. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` and the other `OTEL_*` variables | (unset) | Telemetry is exported only when the endpoint is set. |

## Telemetry

| Signal | What Sentinel gets |
| --- | --- |
| Metrics | `http.server.request.duration` (buckets up to 60 s, so p95 isn't capped at 10 s), `db.pool.connections_in_use`, `db.pool.connections_max`, `payments.processed{outcome}`, runtime metrics. The pool gauge reads Npgsql's own pool counters from memory and never opens a connection, so it keeps reporting during exhaustion. |
| Traces | `POST /payments` with two children: `db.connect` (waiting for a pooled connection; about 15 s and an error during the incident) and `INSERT payments`. |
| Logs | `Payment <id> processed in <n> ms`, and `Payment failed: Npgsql.NpgsqlException (0x80004005): The connection pool has been exhausted, ...` with the trace id. |

Resource attributes: `service.name=payments-api`, `service.version`, `deployment.environment`.

## Run and test (PowerShell)

```powershell
cd demo\PaymentsApi
$env:ConnectionStrings__Payments = "Host=localhost;Port=5432;Database=payments;Username=<user>;Password=<password>"
dotnet run --project src

# All tests that CI runs. Database tests use ConnectionStrings__Payments when set, otherwise Testcontainers (Docker).
dotnet test --solution PaymentsApi.sln

# The bug tests (UI-T07). They pass only while the leak is in the code, so CI never runs them.
dotnet test --solution PaymentsApi.sln --explicit only
```

| Test | What it proves |
| --- | --- |
| UI-T04 | A valid payment returns 201. |
| UI-T05 | An amount of 0 or less, or an unknown currency, returns 400 with a field error. |
| UI-T06 | Bug off: 500 payments leave 0 connections in use. |
| UI-T07 (explicit) | Bug on: once every pooled connection has leaked, later payments fail with 500 and the pool-exhausted log. |
| UI-T08 | `/health` reports the database status; `/version` reports the build version. |
| UI-T09 | The pool gauges and request duration are exported. |

## Image

`Dockerfile` builds from this folder (`docker build -t payments-api .`). It installs no packages: the deploy stacks'
healthcheck runs `dotnet PaymentsApi.dll healthcheck`. It runs as the non-root `app` user and listens on 8080.
