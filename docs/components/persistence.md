# Persistence (PL-03)

Owner: Dev 1. Code: `src/Sentinel.Infrastructure/Persistence`. Tests: `tests/Sentinel.IntegrationTests/Persistence`
(PL-T01..PL-T03).

EF Core 10 on Npgsql 10, one `SentinelDbContext`, an initial migration (`InitialSchema`) that creates 23
tables, the CHECK constraints and the evidence trigger, and later ones on top. `SavedSettings` adds two more: 25 tables.

## Tables by area

| Area | Tables |
| --- | --- |
| Catalog | Users, Projects, Services, Environments (staging/production CHECK), Repositories, DetectionRules |
| Telemetry | TelemetryLogs (stored `BodyTsv` tsvector + GIN index for log search), TelemetrySpans |
| Incident | Incidents, IncidentEvents, Evidence, Investigations, AgentRuns, Findings |
| Remediation | Remediations, ValidationRuns, Approvals |
| Delivery | Deployments, PipelineRuns, DeploymentVerifications |
| Platform (extra) | Jobs, WebhookDeliveries, IdempotencyKeys, Settings, HostReports |

The 20 SRS tables follow SRS section 9. Enums are stored as text with a `CK_<Table>_<Column>` CHECK constraint
listing the allowed names, so a typo in hand-written SQL fails loudly. JSON columns are `jsonb` mapped to `string`;
`Findings.EvidenceIds` is `uuid[]`; `Findings.Confidence` is `numeric(3,2)` with a 0..1 CHECK.

### The five extra tables and why

- **Jobs**: the Postgres job queue (deep-end T2/O2, PL-10). `NotBefore` replaces `Task.Delay`; `LeasedUntil`,
  `LeaseOwner` and `FencingToken` give leases with fencing. The partial unique index `UX_Jobs_ActivePerIncident`
  (`IncidentId` where `Status IN ('Queued','Running')`) guarantees at most one active job per incident.
- **WebhookDeliveries**: GitHub `X-GitHub-Delivery` dedup and raw-body audit for PL-15.
- **IdempotencyKeys**: stored result of external side effects (open PR, dispatch workflow) so a retried job returns
  the first result instead of acting twice.
- **Settings**: values an Approver saved on the Settings page, with who and when (PL-25, [settings.md](settings.md)).
- **HostReports**: one row per process (Api, Worker) with the values it runs with, which secrets are set, and its health.

## Rules the schema enforces

- **Evidence is append-only.** A `BEFORE UPDATE OR DELETE` trigger on `"Evidence"` raises
  `Evidence is append-only`. Even hand-written SQL cannot rewrite it (PL-T02). Deleting an incident that has
  evidence is blocked too, because the cascade hits the trigger; intended, since incidents are never deleted.
- **Optimistic concurrency.** `Incidents.RowVersion` maps to the `Incidents.Version` column (bigint). Every
  writer of incident state bumps it: `EfIncidentStore.SaveAsync` and `IncidentCommands.CloseAsync`. Two writers
  that loaded the same version: the second save matches zero rows and EF throws (PL-04, CT-09). It used to be the
  `xmin` system column, but xmin also changes when the event publisher bumps `LastSequence`, so the orchestrator's
  own events made its loaded copy stale and every investigation died on retries (migration `IncidentVersion`).
  A save never writes `LastSequence`; the caller's copy of it may be behind the publisher.
- **Gap-free event sequence.** `Incidents.LastSequence` (default 0) is bumped with `UPDATE ... RETURNING` in the
  same transaction that inserts the `IncidentEvents` row; `(IncidentId, Sequence)` is unique. Never a Postgres
  `SEQUENCE` (deep-end O3; implemented in PL-09).
- **Workflow version.** `Incidents.WorkflowVersion` defaults to 1 (deep-end O5).

## Migrations run once (deep-end R4, ADR 0009)

Normal startup never migrates. Apply migrations with the dedicated mode, which takes a Postgres advisory lock so two
copies cannot race, and exits 0:

```powershell
dotnet run --project src/Sentinel.Api -- migrate
```

or `.\scripts\dev.ps1 migrate`. Connection string: `ConnectionStrings:Sentinel`, else `SENTINEL_DB`, else the dev
default `Host=localhost;Port=5432;Database=sentinel;Username=sentinel;Password=sentinel-dev-password`.

### Adding a migration

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/Sentinel.Infrastructure --startup-project src/Sentinel.Api --output-dir Persistence/Migrations
dotnet build -warnaserror
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T01"
```

The design-time factory reads `SENTINEL_DB`. Hand-written SQL (triggers, functions) goes into `Up()` with a matching
drop at the start of `Down()`; PL-T01 proves the down path.

### Resetting the dev database

```powershell
.\scripts\dev.ps1 reset     # drops the postgres volume and starts the stack again
.\scripts\dev.ps1 migrate
```

If another Postgres already listens on 5432 on your machine, set `POSTGRES_PORT` (for example 55432) in `.env` and
use the same port in `SENTINEL_DB`.

## Tests

`PostgresFixture` starts one `postgres:16-alpine` container per test collection (Testcontainers); each test gets its
own database, so tests never share rows. Docker Desktop must be running.

```powershell
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T01|Id=PL-T02|Id=PL-T03"
```

| Id | Test |
| --- | --- |
| PL-T01 | `Migrate_UpThenDownToZero_CreatesThenRemovesAllTables`: 25 tables up, idempotent re-run, none after migrating to 0 |
| PL-T02 | `Evidence_RawUpdateOrDelete_IsRejectedByTrigger`: raw UPDATE and DELETE throw `PostgresException` |
| PL-T03 | `Jsonb_AgentRunAndValidationReport_RoundTripUnchanged`: nested objects, arrays, unicode, large numbers |
