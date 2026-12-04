# 0003: Events stored with a per-incident sequence; SignalR is only a doorbell

- Status: accepted
- Date: 2026-12-04
- Task: PL-09 (deep-end O3, O8, R1, R2)

## Context

The UI shows a live incident timeline. Events come from the orchestrator (worker process) and from the API. Clients
disconnect, the API restarts, and two writers can publish for the same incident at the same time. The UI reducer
must be able to tell "I missed something" from "nothing happened".

## Decision

`PublishAsync` writes the event in one transaction: `UPDATE "Incidents" SET "LastSequence" = "LastSequence" + 1
... RETURNING`, `INSERT INTO "IncidentEvents"`, and `pg_notify`. Only after commit does the API's listener load the
row and broadcast it over SignalR. Clients dedup by sequence and recover gaps with
`GET /timeline?afterSequence=n`. Payloads carry ids and summaries, at most 16 KB.

## Consequences

- Gap-free, strictly increasing sequences per incident; a gap on the client always means "refetch".
- Writers of one incident serialise on its row lock; different incidents never contend.
- The worker needs no SignalR connection: Postgres NOTIFY carries the doorbell to the API.
- Each publish changes the incident row's `xmin` (the store's concurrency token): callers reload after publishing
  before saving again.
- NOTIFY is best-effort; anything missed while the listener reconnects is recovered from the timeline.

## Alternatives rejected

- **Postgres `SEQUENCE` / identity per event**: leaves gaps on rollback; the reducer could not trust a gap.
- **SignalR as the source of truth** (broadcast, then store): a crash loses or reorders events.
- **A message broker (RabbitMQ, Redis pub/sub)**: another service for something Postgres already does at our scale.
- **Separate outbox table plus relay poller**: adds latency and a second copy of every event; IncidentEvents
  already is the outbox.
