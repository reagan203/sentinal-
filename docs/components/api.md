# API: reads (PL-05) and writes (PL-18)

Owner: Dev 1. Code: `src/Sentinel.Api/Controllers`, `src/Sentinel.Api/Http`, `src/Sentinel.Infrastructure/Persistence/Queries`.
Contract: `contracts/openapi.yaml` (46 routes). Requests: `docs/api/bruno` (open the folder in Bruno, pick the `dev` environment).

## Conventions

- ASP.NET Core controllers, attribute routes under `/api/v1`. JSON camelCase, enums as strings.
- Incident routes take the uuid **or** the key: `/incidents/INC-1042` and `/incidents/7b1e...1042` are the same
  resource (keys are case-insensitive). Every other `{id}` is a uuid.
- Reads are `AsNoTracking` projections to response records in `Persistence/Queries/ReadModels.cs`; entities never
  leave the query layer.
- Lists take `page` (>= 1, default 1) and `pageSize` (1..100, default 20) and return
  `{ items, page, pageSize, total }`. Incidents are newest first and filter on `status` and `severity`.
- `GET /incidents/{id}/timeline?afterSequence=n` returns the stored events with sequence > n, in order: the reconnect
  gap fill for the SignalR client (see realtime.md).
- `/services/{id}/health` and `/metrics` read through `ITelemetryQuery`. With the Fake adapter they replay the INC-1042
  fixture (its last 60 s is "now") and return `"simulated": true` (SRS 2.5). Health: Critical when one of the service's
  enabled detection rules would fire (seeded: error rate > 10%, p95 > 2 s, pool > 90%), Healthy at the FR-18 bar (error rate < 1%, pool < 70%), else Degraded.
- `/incidents/{id}/report` is `text/markdown`; `/remediations/{id}/diff` is `text/x-diff`.

## Errors

Every error is `application/problem+json` (RFC 9457) with a `traceId` extension:

| Status | When |
| --- | --- |
| 400 | FluentValidation or binding failure; `errors` maps field to messages |
| 401 / 403 | from PL-06 (auth) |
| 404 | `NotFoundException` (unknown id or key) |
| 409 | `ConflictException`, `ConcurrencyException`, `InvalidTransitionException`; `InvalidStateException` adds type `https://sentinel.dev/problems/invalid-state` and a `currentState` extension |
| 500 | anything else; no stack trace outside Development |

`DomainExceptionHandler` (an `IExceptionHandler`) does the mapping, so controllers just call the query classes.

## OpenAPI and CT-14

In Development the live document is at `/openapi/v1.json` and Scalar at `/scalar`.

CT-14 (`tests/Sentinel.ContractTests/Contracts/OpenApiLiveDiffTests.cs`) renders the live document from the real
controllers and compares it with `contracts/openapi.yaml`: the same (method, path) set under `/api/v1`, and per
operation the same documented status codes. A contract route that a later task implements is listed in
`tests/Sentinel.ContractTests/ct14-pending.json` with its task id; the test fails if a listed route gets implemented
(remove the line) or if anything else differs. The file must be empty by checkpoint C3.

### Adding a route

1. Check the route and its responses in `contracts/openapi.yaml` (changing the contract needs all three developers).
2. Add the action with `[HttpGet("...")]`, `[ProducesResponseType<T>(200)]` and one `[ProblemResponse(code)]` per
   documented error code.
3. Put the query in the matching `*Queries` class; validate request bodies with an `AbstractValidator<T>` (picked up
   automatically) and `this.ValidateAsync(...)`.
4. Remove the route from `ct14-pending.json`, add a `.bru` request, run
   `dotnet test --filter "Id=CT-14"`.

## Write routes (PL-18)

Code: controllers `IncidentsController`, `RemediationDecisionsController`, `RollbacksController`; commands in
`src/Sentinel.Infrastructure/Remediations` (`IncidentCommands`, `ApprovalCommands`). Every guard runs on the server: the
UI hiding a button is not a check. All POSTs need the Approver role (`ApproverWritesConvention`); the user id is the
JWT `sub` claim.

| Route | Success | Guard and 409 reasons |
| --- | --- | --- |
| `POST /incidents` | 201, `Location: /api/v1/incidents/INC-n` | 400 on a bad body, 404 on an unknown service. Key is the next `INC-n` under an advisory lock; publishes `IncidentDetected` (rule `manual`) |
| `POST /incidents/{id}/investigate` | 202 `{ id, status }` | 409 from Resolved, Closed, Escalated, NeedsHumanInvestigation, RolledBack. Idempotent (CT-12): while an `incident.run` job is active for the incident, the same job id comes back |
| `POST /incidents/{id}/close` | 200 incident | 409 unless Resolved, Escalated or NeedsHumanInvestigation; a conditional update, so a race with the orchestrator also gives 409 |
| `POST /remediations/{id}/approve` | 200 Approval | 409 unless: no decision yet, incident AwaitingApproval, this is the latest attempt, not Superseded, latest validation Passed. Optional `Idempotency-Key` header replays the first answer for 10 minutes |
| `POST /remediations/{id}/reject` | 200 Approval | 400 when `reason` is missing or under 10 characters trimmed; same 409 guards as approve |
| `GET /remediations/{id}/pipeline` | 200 | Viewer+. PR from the gateway's idempotency record (matched on branch), runs ordered by start |
| `POST /services/{id}/rollback` | 201 Rollback (Proposed) | Target is the newest Succeeded deployment in that environment that is not the current version **and** has a Passed verification. 409 when the requested `targetVersion` is unverified or current, or when no verified version exists. Attaches to the service's open incident or creates one; nothing is dispatched |
| `POST /rollbacks/{id}/approve` | 202 Rollback (Approved) | 409 unless Proposed and undecided |

How a decision is stored (approve, reject, rollback approve), in one transaction:
`SELECT State ... FOR UPDATE` on the incident and the guards again, insert the Approvals row (unique per remediation:
the loser of a race gets 409), conditional status update, and an `approval.recorded` job. After commit,
`ApprovalRecorded` is published. The worker's `ApprovalRecordedHandler` dispatches `rollback.yml` for an approved
rollback (idempotency key `rollback:{id}`, `RollbackDispatchedAt` set once, `RollbackTriggered` published) and then
calls `IOrchestrator.OnApprovalAsync`. The API never calls the orchestrator directly.

Rollbacks are `Kind = Rollback` remediations; the environment, target deployment and dispatch time are shadow columns
on Remediations (migration `WriteEndpoints`), so Domain is unchanged. `GET`-side status: Proposed, Approved,
Dispatched, Completed (a Rollback deployment with the target image after dispatch) or Failed (rejected).

## Seed (FR-01)

```powershell
dotnet run --project src/Sentinel.Api -- migrate
dotnet run --project src/Sentinel.Api -- seed      # idempotent; run it as often as you like
```

Creates, with fixed ids that match the contract examples and `fixtures/inc-1042`:

| Row | Id |
| --- | --- |
| Project "Acme Payments" | `5e6d0a2b-0000-4000-8000-000000000001` |
| Service "payments-api" (C#) | `5e6d0a2b-0000-4000-8000-000000000101` |
| Environment staging, http://localhost:5101, no approval | `5e6d0a2b-0000-4000-8000-000000000201` |
| Environment production, http://localhost:5201, approval | `5e6d0a2b-0000-4000-8000-000000000202` |
| Repository (Sentinel:Seed:RepositoryOwner/Name, default acme/sentinel-demo) | `5e6d0a2b-0000-4000-8000-000000000301` |
| Rules ErrorRate 0.10 (min 100 req), LatencyP95 2000 ms, PoolUsage 0.90; 2 windows | `de7ec700-0000-4000-8000-00000000000{1,2,3}` |

## Tests

| Id | Test |
| --- | --- |
| CT-14 | `LiveOpenApi_ComparedWithContract_MatchesExceptPendingRoutes` |
| PL-T12 | `ListIncidents_25SeededWithFilters_PagesAndFiltersCorrectly` (+ 400s for bad paging/filters) |
| PL-T13 | `GetEvidence_ByKeyAndId_ReturnsSourceToolCallIdAndJsonContent` |
| PL-T14 | `Get_UnknownId_Returns404ProblemJson` (11 routes) |
| PL-T15 | `Timeline_AfterSequence10_ReturnsOnly11OnwardsInOrder` |
| - | seed idempotency + catalog reads; registration 201/400/404 |
| PL-T39 | `WriteApiTests`: approve 409 in each wrong state, not-latest attempt, reject 400s, approve happy path + Idempotency-Key replay, create/close, pipeline, rollback never targets an unverified version, dispatch once |
| PL-T40 | `Approve_TwoApproversInParallel_One200One409OneRow` (4 parallel requests: one 200, three 409, one row) |
| CT-12 | `Investigate_Twice_202SameJob_ClosedIncident409` |

```powershell
dotnet test --filter "Id=CT-14|Id=PL-T12|Id=PL-T13|Id=PL-T14|Id=PL-T15|Id=PL-T39|Id=PL-T40|Id=CT-12"
```
