# Incident store (PL-04)

Owner: Dev 1. Code: `src/Sentinel.Infrastructure/Persistence/EfIncidentStore.cs`. Contract: `IIncidentStore` in
Sentinel.Contracts. Fake: `InMemoryIncidentStore`. Switch: `Sentinel:Adapters:Store = Fake | Real`.

## Aggregate boundary

One incident is one aggregate: the `Incidents` row plus Evidence, Findings, Investigations (with AgentRuns) and
Remediations (with ValidationRuns and Approvals). `GetAsync` loads all of it in one split query, no tracking, with
children in a stable order (evidence by ObservedAt, agent runs by StartedAt, remediations by Attempt). Events
(`IncidentEvents`) are not part of the aggregate: they are written by the event publisher (PL-09).

`SaveAsync` writes the whole aggregate in one transaction:

- new incident (RowVersion 0): inserts the graph;
- existing incident: updates the incident row, upserts children by Id and deletes children that are no longer in
  the aggregate (same observable behaviour as the fake);
- evidence is insert-only: an existing evidence item that differs (compared as JSON, because jsonb normalises text)
  throws `InvalidOperationException` and nothing is written; the database trigger is the second line of defence;
- every Finding.EvidenceIds element must be evidence of the same incident (stored or new in this save), otherwise
  `UnknownEvidenceException` lists the missing ids (SRS 9 rule).

`AppendEvidenceAsync` inserts with `ON CONFLICT ("Id") DO NOTHING`: duplicates are ignored, never updated, and a
missing incident throws `NotFoundException`.

## Concurrency model (deep-end O2)

`Incidents.RowVersion` is Postgres `xmin`. Every save issues `UPDATE "Incidents" ... WHERE "Id" = @id AND xmin =
@loaded`, even when only children changed, so the version doubles as a fencing token: a writer holding a stale
aggregate (a worker whose lease expired, a second API request) always loses. On success the new xmin is written back
to `incident.RowVersion`, so the caller can keep working with the same instance.

A lost race surfaces as `Sentinel.Domain.ConcurrencyException` naming the incident id. It is thrown when the loaded
version differs, when the guarded UPDATE matches zero rows, or when two writers insert the same new incident.

### What callers must do on ConcurrencyException

Reload the aggregate with `GetAsync`, re-evaluate the decision against the new state (the other writer may have moved
the incident on, for example to Escalated), and only then save again. Never retry the same write with a patched
RowVersion: that would overwrite the other writer's decision. In the job runner (PL-10) the job simply ends; the
next job run starts from the stored state.

## Transactions and retries

The store uses a pooled `IDbContextFactory<SentinelDbContext>` (one short-lived context per call) and Npgsql's retrying
execution strategy. The transaction runs inside `CreateExecutionStrategy().ExecuteAsync`, so a transient failure
retries the whole load-check-write unit, never half of it.

## Tests

```powershell
dotnet test tests/Sentinel.ContractTests --filter "Id=CT-08|Id=CT-09"
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T04|Id=PL-T05"
```

| Id | Test |
| --- | --- |
| CT-08, CT-09 | `EfIncidentStoreContractTests`: the same 7 assertions as the fake, on a fresh migrated Postgres per test |
| PL-T04 | `SaveAsync_FullAggregate_ReloadsIdentically`: 9 evidence, 3 findings, 4 agent runs, remediation + validation run |
| PL-T05 | `SaveAsync_ConcurrentStatusUpdates_ExactlyOneSucceeds`: two parallel writers, exactly one ConcurrencyException |

Docker Desktop must be running (Testcontainers). To try it in the API, set `Sentinel__Adapters__Store=Real` and a
`ConnectionStrings__Sentinel` that points at a migrated database.
