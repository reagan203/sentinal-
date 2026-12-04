# 0004: Metrics in Prometheus, logs and traces in Postgres

- Status: accepted
- Date: 2026-12-04
- Task: PL-07 (deep-end T1, T2, T10)

## Context

Sentinel needs metrics for detection and verification (error rate, p95 latency, pool usage) and logs and traces as
evidence for the agents. We have 48 hours and three developers, and every extra container is something to run,
configure and explain in the demo.

## Decision

All telemetry goes through one OpenTelemetry Collector. Metrics go to Prometheus (Collector Prometheus exporter,
scraped every 5 s). Logs and traces go to Sentinel's own OTLP/HTTP JSON ingest endpoints and are stored in
Postgres (`TelemetryLogs` with a full-text `tsvector` index, `TelemetrySpans`), written with binary COPY.

## Consequences

- Detection and verification use PromQL; evidence search uses SQL. One database to back up and reset.
- Postgres volume is fine at demo scale; a retention job (`telemetry.prune`) keeps it bounded.
- Sentinel parses OTLP JSON itself (no protobuf dependency), and redacts secrets a second time before storage.
- Labels must stay bounded (route template, status code, environment); a unit test guards against id-like tags.

## Alternatives rejected

- **Loki + Tempo/Jaeger**: the "right" production answer, but two more services, two more query languages and
  another adapter for the agents to learn; not worth it in 48 h.
- **Everything in Postgres** (metrics too): we would have to build rate/percentile maths that PromQL gives for free.
- **Everything in Prometheus**: Prometheus cannot store log lines or traces.
