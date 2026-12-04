# Golden fixture INC-1042

Shared (all three developers approve changes). Dev 2 leads J-04; Dev 1 owns `deployments.json`, the OTLP samples
in `fixtures/otlp/`, and the metric-name alignment. This first version is **hand-built** (SRS 13.2 allows it)
and deterministic; replace `telemetry/*` with Dev 3's recording from the real PaymentsApi when it exists, keeping
the same shapes.

| File | Content |
| --- | --- |
| `telemetry/metrics.json` | 30 min at 15 s resolution. `series` keys are exactly `Sentinel.Contracts.MetricNames` logical names (error_rate, request_rate, request_count, p95_latency_ms, pool_in_use, pool_max, pool_usage_pct, traffic_absent). |
| `telemetry/logs.json` | 412 log records; pool timeouts use Npgsql's real message (deep-end T4): "The connection pool has been exhausted, either raise 'Max Pool Size' (currently 100) or 'Timeout' (currently 15 seconds)". |
| `telemetry/spans.json` | 60 traces (root `POST /payments`, child `db.connect`, slow after the bad deploy). |
| `deployments.json` | v1.4.1 (good, 3f8a2b7) and v1.4.2 (bad, 9c41e2d) deployed 4 minutes before the incident. |
| `repo/files/**` | PaymentsApi source at v1.4.2 (repository-relative paths). |
| `repo/commits.json` | 3 commits, newest first, with changed files and unified diffs. |
| `repo/expected-fix.diff` | The correct fix (`await using var conn = ...`). |
| `events.json` | Expected event stream: 64 events, `offsetMs` relative timings, happy path. |
| `events-failure-paths.json` | RollbackTriggered and IncidentEscalated samples (failure-path only). |
| `expected.json` | Correct answers: root cause, file, method, line range, commit. |

Time base: v1.4.2 deployed 2026-11-28T14:27:00Z, incident opened 14:31:05Z.
