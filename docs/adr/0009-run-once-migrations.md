# 0009: Migrations run once by a dedicated migrate step

- Status: accepted
- Date: 2026-12-04
- Task: PL-03 (deep-end R4)

## Context

Sentinel.Api and Sentinel.Worker share one Postgres database. With `Database.Migrate()` at startup, every replica
(two API copies during a deploy, the worker, test hosts) would race to apply the same migration, and a failed
migration would take the application down in a crash loop instead of failing one visible step.

## Decision

Normal startup never migrates. `Sentinel.Api migrate` (`dotnet run --project src/Sentinel.Api -- migrate`, or
`scripts/dev.ps1 migrate`) applies pending migrations and exits 0. It holds a Postgres session advisory lock
(`pg_advisory_lock`) for the duration, so two concurrent migrators serialise and the second one finds nothing to do.
Deploy pipelines and the demo compose run it as a one-shot step before starting the app.

## Consequences

- A fresh database needs the migrate step; the app fails fast with a clear SQL error if the schema is missing.
- Dev 2 and Dev 3 run `.\scripts\dev.ps1 migrate` after pulling a branch that adds a migration.
- Integration tests migrate their own throwaway databases through the same code path (PL-T01).

## Alternatives rejected

- **Migrate at startup**: races between replicas, crash loops on failure.
- **Idempotent SQL scripts (`dotnet ef migrations script --idempotent`) applied by psql**: adds a psql dependency to
  the pipeline and loses the advisory lock; worth revisiting only if the app image must not contain migrations.
- **EF migration bundles**: a separate executable per release; more CI work for no benefit at our size.
