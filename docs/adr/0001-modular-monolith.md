# 0001. Modular monolith: one API, one worker

- Status: accepted
- Date: 2026-12-04
- Refs: SRS 5, 5.2

## Context

Three developers have 48 hours. Sentinel needs HTTP routes, a real-time hub, webhook intake, a durable job runner,
an orchestrator, agents and adapters to Postgres, Prometheus, GitHub and Docker.

## Decision

Build a modular monolith: `Sentinel.Api` (HTTP, SignalR, webhooks) and `Sentinel.Worker` (job queue host) share
class libraries. Project references point inwards only: Contracts -> Domain; Application -> Contracts;
Agents -> Application; Infrastructure -> Contracts; Api/Worker -> everything. Ownership follows folders.

## Consequences

- One deployable image per host, one database, one set of migrations.
- The compiler enforces the architecture: Infrastructure cannot call Application.
- Dev 2 codes against interfaces in Contracts; Dev 1 swaps fakes for real adapters by configuration.

## Alternatives rejected

- Microservices: network contracts, service discovery and N pipelines for no demo value in 48 h.
- A single project: no compile-time boundary between agents and infrastructure.
