using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.IntegrationTests.Persistence;

/// <summary>PL-20 database half of the demo reset (deep-end R3). The full script run is PL-T43 (tests/scripts/reset.bats).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class DemoResetTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Id", "PL-T43")]
    public async Task Reset_FullDemoState_RuntimeTablesEmptyCatalogAndDeploymentHistoryKept()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var incident = await SchemaTests.SeedIncidentAsync(cs, ct);
        Guid production, verified;
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var remediation = new Remediation { Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = RemediationKind.CodePatch, Status = RemediationStatus.Approved, Diff = "diff", CreatedAt = Now };
            var user = new User { Id = Guid.NewGuid(), Name = "Approver", Email = "a@test.local", PasswordHash = "x", Role = UserRole.Approver, CreatedAt = Now };
            var env = new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = incident.ServiceId, Name = "production", BaseUrl = "http://payments-prod:8080", RequiresApproval = true };
            production = env.Id;
            db.Users.Add(user);
            db.Environments.Add(env);
            db.Remediations.Add(remediation);
            db.Approvals.Add(new Approval { Id = Guid.NewGuid(), RemediationId = remediation.Id, UserId = user.Id, Decision = ApprovalDecision.Approved, CreatedAt = Now });
            db.Evidence.Add(new EvidenceItem(Guid.NewGuid(), incident.Id, EvidenceType.Log, "logs", "call-1", """{"count":412}""", Now));
            db.Jobs.Add(new Job { Id = Guid.NewGuid(), Kind = "incident.run", IncidentId = incident.Id, Status = JobStatus.Queued, NotBefore = Now, CreatedAt = Now });
            db.IdempotencyKeys.Add(new IdempotencyKey { Key = "pr:INC-1042:abc", Operation = "OpenPullRequest", Result = "{}", CreatedAt = Now });
            db.TelemetryLogs.Add(new TelemetryLog { Timestamp = Now, ServiceName = "payments-api", Environment = "production", Severity = "Error", Body = "pool exhausted", Attributes = "{}" });
            var good = new Deployment
            {
                Id = Guid.NewGuid(), ServiceId = incident.ServiceId, EnvironmentId = env.Id, Version = "1.4.1", CommitSha = "abc1234",
                ImageTag = "ghcr.io/acme/payments-api:1.4.1-abc1234", Type = DeploymentType.Normal, Status = DeploymentStatus.Succeeded,
                TriggeredBy = "github-actions#1", StartedAt = Now.AddHours(-2), FinishedAt = Now.AddHours(-2),
            };
            var bad = new Deployment
            {
                Id = Guid.NewGuid(), ServiceId = incident.ServiceId, EnvironmentId = env.Id, Version = "1.4.2", CommitSha = "def5678",
                ImageTag = "ghcr.io/acme/payments-api:1.4.2-def5678", Type = DeploymentType.Normal, Status = DeploymentStatus.Succeeded,
                TriggeredBy = "github-actions#2", StartedAt = Now.AddHours(-1), FinishedAt = Now.AddHours(-1),
            };
            verified = good.Id;
            db.Deployments.AddRange(good, bad);
            db.Entry(bad).Property(DeploymentConfiguration.RemediationIdColumn).CurrentValue = remediation.Id; // kept row pointing at a truncated one
            db.DeploymentVerifications.Add(new DeploymentVerification { Id = Guid.NewGuid(), DeploymentId = good.Id, Result = VerificationResultKind.Passed, Reason = "ok", CheckedAt = Now });
            db.DeploymentVerifications.Add(new DeploymentVerification { Id = Guid.NewGuid(), DeploymentId = bad.Id, Result = VerificationResultKind.Failed, Reason = "errors", CheckedAt = Now });
            await db.SaveChangesAsync(ct);
        }

        var constraintsBefore = await CountAsync(cs, "SELECT count(*) FROM pg_constraint WHERE contype = 'f'", ct);
        for (var run = 0; run < 3; run++) // repeatable, and fast every time
        {
            var sw = Stopwatch.StartNew();
            await using var db = PostgresFixture.CreateContext(cs);
            var result = await DemoReset.ResetAsync(db, NullLogger.Instance, ct);
            sw.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));

            result.ProductionImageTag.ShouldBe("ghcr.io/acme/payments-api:1.4.1-abc1234"); // newest VERIFIED, not newest
            result.ProductionVersion.ShouldBe("1.4.1");
            result.TruncatedTables.ShouldContain("Incidents");
            result.TruncatedTables.ShouldContain("Evidence");
            result.TruncatedTables.ShouldNotContain("Deployments");
        }

        foreach (var table in new[] { "Incidents", "IncidentEvents", "Evidence", "Remediations", "Approvals", "Jobs", "IdempotencyKeys", "TelemetryLogs", "TelemetrySpans", "WebhookDeliveries", "PipelineRuns", "AgentRuns" })
        {
            (await CountAsync(cs, $"""SELECT count(*) FROM "{table}" """, ct)).ShouldBe(0, table);
        }

        (await CountAsync(cs, """SELECT count(*) FROM "Users" """, ct)).ShouldBe(1);
        (await CountAsync(cs, """SELECT count(*) FROM "Services" """, ct)).ShouldBeGreaterThan(0);
        (await CountAsync(cs, $"""SELECT count(*) FROM "Environments" WHERE "Id" = '{production}'""", ct)).ShouldBe(1);
        (await CountAsync(cs, """SELECT count(*) FROM "Deployments" """, ct)).ShouldBe(2);
        (await CountAsync(cs, """SELECT count(*) FROM "DeploymentVerifications" """, ct)).ShouldBe(2);
        (await CountAsync(cs, """SELECT count(*) FROM "Deployments" WHERE "RemediationId" IS NOT NULL""", ct)).ShouldBe(0);
        (await CountAsync(cs, $"""SELECT count(*) FROM "Deployments" WHERE "Id" = '{verified}'""", ct)).ShouldBe(1);
        (await CountAsync(cs, "SELECT count(*) FROM pg_constraint WHERE contype = 'f'", ct)).ShouldBe(constraintsBefore); // FKs restored
        (await CountAsync(cs, """SELECT count(*) FROM pg_trigger WHERE tgname = 'evidence_append_only'""", ct)).ShouldBe(1);
    }

    private static async Task<long> CountAsync(string cs, string sql, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
