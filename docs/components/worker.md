# Worker and job queue (PL-10)

`Sentinel.Worker` runs jobs from the Postgres `Jobs` table. The API and the worker can both enqueue jobs through
`IJobScheduler`. Only the worker claims and runs them.

| File | Role |
|---|---|
| `src/Sentinel.Infrastructure/Jobs/JobQueue.cs` | All job SQL: claim, heartbeat, complete, fail, release, bury, enqueue |
| `src/Sentinel.Infrastructure/Jobs/PostgresJobScheduler.cs` | `IJobScheduler`. Stores the W3C traceparent (T9). |
| `src/Sentinel.Infrastructure/Jobs/JobContext.cs` | `IJobHandler`, `JobContext`, `AmbientJob` |
| `src/Sentinel.Worker/JobRunner.cs` | The loop: N slots, heartbeat, fencing, retries, graceful shutdown |
| `src/Sentinel.Worker/StartupGate.cs` | Waits for a migrated database before the first claim (R4) |
| `src/Sentinel.Worker/Jobs/*` | `incident.run`, `telemetry.prune`, `dev.sleep` (Development only), placeholder orchestrator |
| `src/Sentinel.Api/Controllers/DevJobsController.cs` | `POST /api/v1/dev/jobs` (Development only) |
| `scripts/kill-worker-test.ps1` | Kills a worker mid-job and shows another worker finishing it |

## Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Queued: EnqueueAsync (NotBefore = now or later)
    Queued --> Running: claim (NotBefore <= now(), FencingToken+1, Attempts+1)
    Running --> Running: heartbeat (LeasedUntil = now()+lease)
    Running --> Running: lease expired, another worker claims (FencingToken+1)
    Running --> Done: handler returned (continuations inserted in the same transaction)
    Running --> Queued: handler threw, Attempts < Max (NotBefore = now()+backoff)
    Running --> Queued: graceful shutdown release (attempt not counted)
    Running --> Dead: handler threw, Attempts = Max / lease expired on the last attempt
    Running --> Failed: not retryable (no handler for the kind)
    Done --> [*]
    Dead --> [*]
    Failed --> [*]
```

## Claiming, leases and fencing (deep-end O2, O4)

**Claiming.**
- A claim is one `UPDATE … WHERE "Id" = (SELECT … FOR UPDATE SKIP LOCKED) RETURNING …`, so many workers can share
  the table without taking the same job twice.
- Every comparison uses the **database clock** (`now()`), never the worker's clock.
- A job can be claimed when either:
  - it is `Queued` and `NotBefore <= now()`; or
  - it is `Running` with `LeasedUntil < now()` (its worker died) and still has attempts left.
- Jobs of an incident that already has a `Running` job with a live lease are skipped. Each claim runs
  in a short transaction that takes `pg_advisory_xact_lock` first, so two workers cannot both pass that check.
- On top of that, the partial unique index `UX_Jobs_ActivePerIncident` allows only one Queued/Running job per
  incident. PL-T21 drops that index and checks that the claim query alone keeps the "one at a time" guarantee.

**Leases.**
- The default lease is 60 s, renewed by a heartbeat every 20 s.
- If a heartbeat updates 0 rows, another worker now owns the job, so the handler's `CancellationToken` is cancelled
  at once.

**Fencing.**
- Every claim increments `FencingToken`.
- Heartbeat, complete, fail and release all carry `AND "FencingToken" = @token`. A worker that paused past its lease
  (GC pause, laptop sleep, `kill -9` followed by a zombie) cannot overwrite the new owner's result: its update
  matches no rows and is logged as "Lost the lease".

**Retries.**
- Backoff is `RetryBaseDelay × 2^(attempt-1)`; the default base is 5 s.
- After `MaxAttempts` (default 3) the job is `Dead`, logged at Error level, and `LastError` keeps the exception.
- A job whose lease expires on its last attempt is also marked `Dead`. That is a job that keeps killing its worker.
  A sweep runs once per lease period.

**Graceful shutdown.**
1. The worker stops claiming.
2. Running jobs get `ShutdownGrace` (30 s) to finish.
3. Then their token is cancelled and the job goes back to `Queued`, due now, without spending an attempt.
4. The host's shutdown timeout is set to the grace period plus 10 s.

## Durable timers (O4)

A timer is a job with a future `NotBefore`. Never use `Task.Delay` to wait minutes. A restart loses nothing,
because the row is in Postgres.

**For Dev 2's orchestrator:** call `IJobScheduler.EnqueueAsync(JobKinds.IncidentRun, incidentId, payload, notBefore, ct)`
from inside the running `incident.run` job. Because only one active job may exist per incident, a plain insert
would just return the running job's own id. The scheduler detects this case (same incident as the job running on
this async flow, `AmbientJob`) and records the call as a **continuation**:
- The continuation is inserted in the same transaction that marks the current job Done.
- It is dropped if the current attempt fails, because the retry will schedule it again.
- The returned id is the id the continuation will have.

Handlers can also call `context.Then(kind, incidentId, payload, notBefore)` directly.

## Tracing (T9)

`EnqueueAsync` stores `Activity.Current.Id` (W3C `traceparent`) in `Jobs.TraceParent`. The runner starts
`job <kind>` on the `Sentinel.Worker` ActivitySource with that context as parent. A trace therefore runs from the API
request that created the incident, through every worker step, to the last verification job. Exporting worker traces
to the Collector is a future extension (EXT); the ActivitySource is ready.

## Handlers

```csharp
public sealed class MyHandler(IOrchestrator orchestrator) : IJobHandler
{
    public string Kind => "my.kind";
    public Task HandleAsync(JobContext context, CancellationToken ct) => ...; // throw = retry with backoff
}

// Registration (Worker): one DI scope per job, so scoped dependencies are fine.
services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, MyHandler>());
```

| Kind | What it does |
|---|---|
| `incident.run` | `IOrchestrator.StartInvestigationAsync(incidentId)`. Until Dev 2 registers the real orchestrator (AI-02), `PlaceholderOrchestrator` logs the call. Register yours before or after `AddSentinelWorker`: the placeholder is added with `TryAdd`. |
| `telemetry.prune` | Deletes `TelemetryLogs` / `TelemetrySpans` older than 6 h in batches of 5,000 with a 200 ms pause between batches (R3), then schedules itself 10 minutes later. One chain is seeded at worker start, under an advisory lock. |
| `dev.sleep` | Development only: sleeps `payload.seconds`. Used by the kill script. |

`system.heartbeat` (EXT) is not implemented yet.

## Configuration (`Sentinel:Jobs`)

| Key | Default |
|---|---|
| `Slots` | 2 |
| `LeaseDuration` | `00:01:00` |
| `HeartbeatInterval` | `00:00:20` (must be shorter than the lease) |
| `PollInterval` | `00:00:01` (LISTEN/NOTIFY wake-up is EXT, not done) |
| `MaxAttempts` | 3 |
| `RetryBaseDelay` | `00:00:05` |
| `ShutdownGrace` | `00:00:30` |
| `WorkerId` | `machine:pid:random` |
| `Prune:Retention`, `Prune:BatchSize`, `Prune:BatchPause`, `Prune:Every` | 6 h, 5000, 200 ms, 10 min |

**Startup (R4).** The worker does not claim anything until the database is reachable and has no pending
migrations. The API container runs `migrate` first. The gate checks the migration history directly, so the worker
does not depend on the API being up.

## Run it

```powershell
.\scripts\dev.ps1 up
.\scripts\dev.ps1 api        # Development: migrates, serves /api/v1/dev/jobs
dotnet run --project src/Sentinel.Worker
.\scripts\kill-worker-test.ps1
```

Example output of the kill script (10 s job): Running on worker-1 with token 1. After `Stop-Process -Force` the row
is unchanged. After the 10 s lease expires, it is Done on worker-2 with token 2 and attempt 2.

## Inspect the queue

```powershell
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel
```

```sql
-- latest jobs
select "Kind", "Status", "Attempts", "LeaseOwner", "FencingToken", "NotBefore", "LeasedUntil", left("LastError", 80)
from "Jobs" order by "CreatedAt" desc limit 20;
-- due now / stuck
select * from "Jobs" where "Status" = 'Queued' and "NotBefore" <= now();
select * from "Jobs" where "Status" = 'Running' and "LeasedUntil" < now();
-- retry a dead job
update "Jobs" set "Status" = 'Queued', "Attempts" = 0, "NotBefore" = now(), "CompletedAt" = null where "Id" = '<id>';
```

## Tests

| Id | Test (`tests/Sentinel.IntegrationTests/Jobs/JobQueueTests.cs`) |
|---|---|
| PL-T20 | Worker A claims a job and freezes (no heartbeat, as after kill -9). B claims after the 2 s lease, and the job completes with token 2. A's late completion updates 0 rows. |
| PL-T20 | A stolen lease cancels the running handler through the heartbeat |
| PL-T20 | Durable timer: `NotBefore` = now + 2 s is not claimed early, then is claimed |
| PL-T20 | Traceparent is stored and the runner continues the trace |
| PL-T20 | A same-incident enqueue inside a job becomes a continuation, inserted on completion |
| PL-T20 | Retries with backoff, then Dead. An unknown kind is Failed without retry. Graceful shutdown releases the job without spending an attempt. Prune batches and reschedules. |
| PL-T21 | Two queued jobs for one incident (index dropped) and two runners with 2 slots each, sampled every 50 ms: never both Running |
| PL-T21 | A second enqueue for an active incident returns the existing id |

```powershell
dotnet test tests/Sentinel.IntegrationTests -- --filter-trait "Id=PL-T20" --filter-trait "Id=PL-T21"
```
