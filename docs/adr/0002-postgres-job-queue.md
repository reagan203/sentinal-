# 0002: Postgres job queue with leases and fencing

- Status: accepted
- Date: 2026-12-04
- Task: PL-10 (deep-end O2, O4, T9, R3)

## Context

The worker runs long incident investigations, webhook processing, pipeline polling and timers. Work must survive a
worker crash, never run twice at the same time for one incident, and wait for hours without holding a thread
(no `Task.Delay`).

## Decision

A `Jobs` table in the same Postgres database. Workers claim with `FOR UPDATE SKIP LOCKED`, take a lease with an
expiry, and carry a fencing token that every state write checks, so a worker whose lease expired cannot overwrite
the one that took over. Timers are jobs with `NotBefore`. A job is enqueued in the same transaction as the state that
needs it (approvals, deployments, webhook deliveries). Failed jobs retry up to 3 times, then go Dead. At most one
active job per incident.

## Consequences

- No extra infrastructure; job state and business state commit together.
- Polling (1 s) adds up to a second of latency; LISTEN/NOTIFY wake-up is an EXT item.
- Dev 2 schedules timers through `IJobScheduler`, never with delays inside a job.

## Alternatives rejected

- **RabbitMQ / Azure Service Bus**: another moving part, and no transaction with Postgres state (outbox needed anyway).
- **Hangfire**: its own schema and dashboard, no fencing tokens, harder to keep one job per incident.
