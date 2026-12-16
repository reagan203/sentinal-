using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class SchemaTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);

    [Fact]
    [Trait("Id", "PL-T01")]
    [Trait("Category", "Integration")]
    public async Task Migrate_UpThenDownToZero_CreatesThenRemovesAllTables()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(cs);

        await DatabaseMigrator.MigrateAsync(db, NullLogger.Instance, ct);
        var tables = await ListTablesAsync(cs, ct);
        foreach (var table in SentinelDbContext.TableNames)
        {
            tables.ShouldContain(table);
        }
        tables.Except(["__EFMigrationsHistory"]).Count().ShouldBe(23);
        (await db.Database.GetPendingMigrationsAsync(ct)).ShouldBeEmpty();

        // Running the migrator again is a no-op (run-once, idempotent).
        await DatabaseMigrator.MigrateAsync(db, NullLogger.Instance, ct);

        await db.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase, ct);
        var after = await ListTablesAsync(cs, ct);
        after.Intersect(SentinelDbContext.TableNames).ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "PL-T02")]
    [Trait("Category", "Integration")]
    public async Task Evidence_RawUpdateOrDelete_IsRejectedByTrigger()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var incident = await SeedIncidentAsync(cs, ct);
        var evidenceId = Guid.NewGuid();
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Evidence.Add(new EvidenceItem(evidenceId, incident.Id, EvidenceType.Log, "logs", "call-1", """{"count":412}""", Now));
            await db.SaveChangesAsync(ct);
        }

        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);

        var update = await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""UPDATE "Evidence" SET "Source" = 'tampered' WHERE "Id" = @id""", conn);
            cmd.Parameters.AddWithValue("id", evidenceId);
            await cmd.ExecuteNonQueryAsync(ct);
        });
        update.MessageText.ShouldContain("Evidence is append-only");

        var delete = await Should.ThrowAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""DELETE FROM "Evidence" WHERE "Id" = @id""", conn);
            cmd.Parameters.AddWithValue("id", evidenceId);
            await cmd.ExecuteNonQueryAsync(ct);
        });
        delete.MessageText.ShouldContain("Evidence is append-only");

        await using var count = new NpgsqlCommand("""SELECT count(*) FROM "Evidence" WHERE "Source" = 'logs'""", conn);
        ((long)(await count.ExecuteScalarAsync(ct))!).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-T03")]
    [Trait("Category", "Integration")]
    public async Task Jsonb_AgentRunAndValidationReport_RoundTripUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var incident = await SeedIncidentAsync(cs, ct);

        const string input = """{"agent":"log-analyst","tools":["query_logs","search_code"],"window":{"from":"2026-11-28T14:05:00Z","minutes":30},"nested":{"n":1.5,"big":12345678901234567890,"neg":-9007199254740993,"flag":true,"none":null},"unicode":"Zahlung fehlgeschlagen: € 日本語 🚨"}""";
        const string output = """{"findings":[{"kind":"RootCause","confidence":0.92,"evidence":["a","b"]}],"text":"Pool exhausted — \"quoted\""}""";
        const string report = """{"tests":{"passed":41,"failed":0},"suites":[{"name":"PaymentProcessorTests","durationMs":812}]}""";

        var run = new AgentRun { Id = Guid.NewGuid(), Agent = "log-analyst", Model = "fake", Status = AgentRunStatus.Succeeded, Input = input, Output = output, StartedAt = Now };
        var remediation = new Remediation { Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = RemediationKind.CodePatch, Status = RemediationStatus.Proposed, Diff = "diff", CreatedAt = Now };
        var validation = new ValidationRun { Id = Guid.NewGuid(), RemediationId = remediation.Id, Outcome = ValidationOutcome.Passed, Passed = 41, Report = report, Logs = "ok", ExecutedAt = Now };

        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Investigations.Add(new Investigation { Id = Guid.NewGuid(), IncidentId = incident.Id, Status = InvestigationStatus.Running, StartedAt = Now, AgentRuns = [run] });
            db.Remediations.Add(remediation);
            db.ValidationRuns.Add(validation);
            await db.SaveChangesAsync(ct);
        }

        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var loadedRun = await db.AgentRuns.SingleAsync(r => r.Id == run.Id, ct);
            JsonNode.DeepEquals(JsonNode.Parse(loadedRun.Input), JsonNode.Parse(input)).ShouldBeTrue();
            JsonNode.DeepEquals(JsonNode.Parse(loadedRun.Output), JsonNode.Parse(output)).ShouldBeTrue();
            var loadedValidation = await db.ValidationRuns.SingleAsync(v => v.Id == validation.Id, ct);
            JsonNode.DeepEquals(JsonNode.Parse(loadedValidation.Report), JsonNode.Parse(report)).ShouldBeTrue();
        }

        // The column really is jsonb: Postgres can query inside it.
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT ("Report"->'tests'->>'passed')::int FROM "ValidationRuns" WHERE "Id" = @id""", conn);
        cmd.Parameters.AddWithValue("id", validation.Id);
        ((int)(await cmd.ExecuteScalarAsync(ct))!).ShouldBe(41);
    }

    internal static async Task<Incident> SeedIncidentAsync(string cs, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        var project = new Project { Id = Guid.NewGuid(), Name = "Demo", CreatedAt = Now };
        var service = new Service { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "payments-api", Language = "csharp", CreatedAt = Now, Delivery = DemoSeeder.PaymentsDelivery() };
        project.Services.Add(service);
        var incident = new Incident
        {
            Id = Guid.NewGuid(), Key = "INC-" + Random.Shared.Next(1000, 9999), ServiceId = service.Id, Title = "Error rate spike",
            Severity = Severity.High, Fingerprint = "payments-api:error_rate", StartedAt = Now,
        };
        db.Projects.Add(project);
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
        return incident;
    }

    private static async Task<List<string>> ListTablesAsync(string cs, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var names = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }
}
