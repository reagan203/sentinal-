using Sentinel.Domain;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Observability;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Deployments;

/// <summary>Stores a deployment's verdict once: the first one stays, so it never flips. Used by the API's gate and the worker.</summary>
public static class DeploymentVerdicts
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Inserts the verdict (never Pending) unless the deployment already has one.</summary>
    public static async Task StoreAsync(SentinelDbContext db, Guid deploymentId, VerificationResult result, DateTimeOffset checkedAt, CancellationToken ct)
    {
        var reason = result.Reason.Truncate(FieldLimits.VerdictReason);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "DeploymentVerifications" ("Id", "DeploymentId", "Baseline", "Post", "Result", "Reason", "CheckedAt")
            VALUES ({Guid.NewGuid()}, {deploymentId}, CAST({JsonSerializer.Serialize(result.Baseline, Json)} AS jsonb),
                    CAST({JsonSerializer.Serialize(result.Post, Json)} AS jsonb), {result.Result.ToString()}, {reason}, {checkedAt})
            ON CONFLICT ("DeploymentId") WHERE "Result" <> 'Pending' DO NOTHING
            """, ct);
        if (inserted > 0)
        {
            PlatformMetrics.GateVerdict(result.Result.ToString()); // once per deployment, like the stored verdict
        }
    }
}
