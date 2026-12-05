# 0010: Rollback approval in Sentinel, dispatched to a reviewer-free production-rollback environment

- Status: accepted
- Date: 2026-12-04
- Task: PL-12, PL-18 (FR-19, deep-end O1)

## Context

A rollback is the emergency path. It needs a human decision, but a second approval in GitHub after approving in
Sentinel would slow it down and split the audit trail.

## Decision

An Approver proposes a rollback in Sentinel (`POST /services/{id}/rollback`). The target is always the newest
production deployment that is not the current version and passed its gate verification; unverified versions are
refused (409). Approval (`POST /rollbacks/{id}/approve`) is stored with the same guards as a fix approval, and the
worker dispatches `rollback.yml` with idempotency key `rollback:{id}` to the `production-rollback` environment, which
has no reviewers. The approval is recorded in Sentinel's Approvals table and timeline.

## Consequences

- One approval, one audit trail; the dispatch is idempotent, so a retried job never rolls back twice.
- `production-rollback` must only accept `main` and must never be used by other workflows.
- The guard "only verified targets" depends on gate verdicts being stored (PL-16).

## Alternatives rejected

- **Rollback through the normal production environment**: a second reviewer prompt in GitHub during an incident.
- **Sentinel deploying directly**: Sentinel would hold production credentials (SRS 12 forbids it).
