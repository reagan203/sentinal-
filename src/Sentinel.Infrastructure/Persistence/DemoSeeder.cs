using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>
/// FR-01 demo data, idempotent: project "Acme Payments", service "payments-api" with staging and production, the three
/// FR-05 detection rules and the repository row. Fixed ids match contracts/openapi.yaml examples and fixtures/inc-1042.
/// </summary>
public static class DemoSeeder
{
    public static readonly Guid ProjectId = Guid.Parse("5e6d0a2b-0000-4000-8000-000000000001");
    public static readonly Guid ServiceId = Guid.Parse("5e6d0a2b-0000-4000-8000-000000000101");
    public static readonly Guid StagingId = Guid.Parse("5e6d0a2b-0000-4000-8000-000000000201");
    public static readonly Guid ProductionId = Guid.Parse("5e6d0a2b-0000-4000-8000-000000000202");
    public static readonly Guid RepositoryId = Guid.Parse("5e6d0a2b-0000-4000-8000-000000000301");
    public static readonly Guid ErrorRateRuleId = Guid.Parse("de7ec700-0000-4000-8000-000000000001");
    public static readonly Guid LatencyRuleId = Guid.Parse("de7ec700-0000-4000-8000-000000000002");
    public static readonly Guid PoolRuleId = Guid.Parse("de7ec700-0000-4000-8000-000000000003");
    public static readonly Guid ApproverId = Guid.Parse("15e00000-0000-4000-8000-000000000001");
    public static readonly Guid ViewerId = Guid.Parse("15e00000-0000-4000-8000-000000000002");
    public const string ApproverEmail = "approver@acme.test";
    public const string ViewerEmail = "viewer@acme.test";

    /// <summary>How the demo service is fixed and shipped: demo/PaymentsApi, its sandbox image and .github/workflows.</summary>
    public static ServiceDelivery PaymentsDelivery() => new()
    {
        CodePath = "demo/PaymentsApi", PatchFolders = ["src", "tests"], SandboxImage = "sentinel-sandbox-payments:current", DatabaseConnectionName = "Payments",
        CiWorkflow = "payments-ci", CdWorkflow = "payments-cd", RollbackWorkflow = "rollback.yml",
    };

    /// <summary>Additional seeding steps registered by later tasks (PL-06 adds users).</summary>
    public static async Task SeedAsync(SentinelDbContext db, IConfiguration configuration, IClock clock, ILogger logger, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var created = 0;

        if (!await db.Projects.AnyAsync(p => p.Id == ProjectId, ct))
        {
            db.Projects.Add(new Project { Id = ProjectId, Name = "Acme Payments", CreatedAt = now });
            created++;
        }

        if (!await db.Services.AnyAsync(s => s.Id == ServiceId, ct))
        {
            db.Services.Add(new Service { Id = ServiceId, ProjectId = ProjectId, Name = "payments-api", Language = "C#", CreatedAt = now, Delivery = PaymentsDelivery() });
            created++;
        }

        foreach (var (id, name, url, approval) in new[]
                 {
                     (StagingId, EnvironmentNames.Staging, configuration["Sentinel:Seed:StagingUrl"] ?? "http://localhost:5101", false),
                     (ProductionId, EnvironmentNames.Production, configuration["Sentinel:Seed:ProductionUrl"] ?? "http://localhost:5201", true),
                 })
        {
            if (!await db.Environments.AnyAsync(e => e.Id == id, ct))
            {
                db.Environments.Add(new ServiceEnvironment { Id = id, ServiceId = ServiceId, Name = name, BaseUrl = url, RequiresApproval = approval });
                created++;
            }
        }

        foreach (var rule in DetectionRuleDefaults.For(ServiceId))
        {
            rule.Id = rule.Kind switch
            {
                DetectionRuleKind.ErrorRate => ErrorRateRuleId,
                DetectionRuleKind.LatencyP95 => LatencyRuleId,
                DetectionRuleKind.PoolUsage => PoolRuleId,
                _ => rule.Id,
            };
            if (!await db.DetectionRules.AnyAsync(r => r.Id == rule.Id, ct))
            {
                db.DetectionRules.Add(rule);
                created++;
            }
        }

        if (!await db.Repositories.AnyAsync(r => r.Id == RepositoryId, ct))
        {
            db.Repositories.Add(new Repository
            {
                Id = RepositoryId, ProjectId = ProjectId, Provider = Repository.GitHubProvider,
                Owner = configuration["Sentinel:Seed:RepositoryOwner"] ?? "acme",
                Name = configuration["Sentinel:Seed:RepositoryName"] ?? "sentinel-demo",
                DefaultBranch = Repository.UsualBranch,
                InstallationId = long.TryParse(configuration["Sentinel:GitHub:InstallationId"], out var installation) ? installation : null,
            });
            created++;
        }

        // FR-25 users. The password comes from SENTINEL_SEED_PASSWORD (dev default in .env.example only).
        var password = configuration["SENTINEL_SEED_PASSWORD"];
        if (string.IsNullOrEmpty(password))
        {
            logger.LogWarning("SENTINEL_SEED_PASSWORD is not set; seeded users were not created");
        }
        else
        {
            foreach (var (id, email, name, role) in new[]
                     {
                         (ApproverId, ApproverEmail, "Asha Approver", UserRole.Approver),
                         (ViewerId, ViewerEmail, "Victor Viewer", UserRole.Viewer),
                     })
            {
                if (!await db.Users.AnyAsync(u => u.Id == id, ct))
                {
                    var user = new User { Id = id, Email = email, Name = name, Role = role, CreatedAt = now };
                    user.PasswordHash = Auth.UserAccounts.Hash(user, password);
                    db.Users.Add(user);
                    created++;
                }
            }
        }

        await db.SaveChangesAsync(ct);

        // PL-02 slice C: past incidents for the History screen (Development, Demo and Fixture only).
        if (string.Equals(configuration[HistorySeed.ConfigKey], "true", StringComparison.OrdinalIgnoreCase))
        {
            created += await HistorySeed.SeedAsync(db, ServiceId, clock, ct);
        }

        foreach (var step in Steps)
        {
            created += await step(db, configuration, clock, ct);
        }

        logger.LogInformation("Seed complete: {Created} row(s) created", created);
    }

    /// <summary>Extra idempotent seed steps; each returns the number of rows it created.</summary>
    public static List<Func<SentinelDbContext, IConfiguration, IClock, CancellationToken, Task<int>>> Steps { get; } = [];
}
