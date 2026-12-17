using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>What the demo reset kept and where production should be.</summary>
/// <param name="TruncatedTables">Tables emptied, in the order given to TRUNCATE.</param>
/// <param name="ProductionImageTag">Image tag of the newest Succeeded production deployment with a Passed verification.</param>
/// <param name="ProductionVersion">Its version.</param>
public sealed record DemoResetResult(IReadOnlyList<string> TruncatedTables, string? ProductionImageTag, string? ProductionVersion);

/// <summary>
/// PL-20 runtime reset (deep-end R3): TRUNCATE incidents and everything hanging off them, the job queue, webhook
/// deliveries, idempotency records, pipeline runs and telemetry, in one transaction. Never a mass DELETE (the
/// Evidence table is append-only, and TRUNCATE is instant). Keeps users, the catalog (projects, services, environments,
/// repositories, detection rules), the settings and the deployment history, because rollbacks only target verified versions.
/// Git history is never touched.
/// </summary>
public static class DemoReset
{
    /// <summary>Entity types whose rows survive a reset.</summary>
    public static readonly IReadOnlySet<Type> Kept = new HashSet<Type>
    {
        typeof(User), typeof(Project), typeof(Service), typeof(ServiceEnvironment), typeof(Repository), typeof(DetectionRule),
        typeof(Deployment), typeof(DeploymentVerification), typeof(SavedSetting), typeof(HostReport),
    };

    public static async Task<DemoResetResult> ResetAsync(SentinelDbContext db, ILogger logger, CancellationToken ct)
    {
        var entityTypes = db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null && e.GetSchema() is null or "public").ToList();
        var keep = entityTypes.Where(e => Kept.Contains(e.ClrType)).Select(e => e.GetTableName()!).Distinct().ToArray();
        // Except(keep): an owned type (Service.Delivery) counts as an entity type of its own but lives in its owner's table.
        var truncate = entityTypes.Where(e => !Kept.Contains(e.ClrType)).Select(e => e.GetTableName()!).Except(keep).Order(StringComparer.Ordinal).ToArray();

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async token =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var conn = db.Database.GetDbConnection();

            // Kept tables that point at truncated ones (e.g. Deployments.RemediationId): clear the link, drop the
            // constraint for the TRUNCATE, and put it back unchanged before commit.
            var links = new List<(string Name, string Table, string Columns, string Definition)>();
            await using (var cmd = Command(conn, tx.GetDbTransaction(), """
                SELECT c.conname, src.relname, pg_get_constraintdef(c.oid),
                       (SELECT string_agg(quote_ident(a.attname), ',') FROM unnest(c.conkey) k JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k)
                FROM pg_constraint c
                JOIN pg_class src ON src.oid = c.conrelid
                JOIN pg_class tgt ON tgt.oid = c.confrelid
                JOIN pg_namespace n ON n.oid = src.relnamespace
                WHERE c.contype = 'f' AND n.nspname = 'public' AND src.relname = ANY(@keep) AND tgt.relname = ANY(@truncate)
                """))
            {
                Add(cmd, "keep", keep);
                Add(cmd, "truncate", truncate);
                await using var reader = await cmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    links.Add((reader.GetString(0), reader.GetString(1), reader.GetString(3), reader.GetString(2)));
                }
            }

            foreach (var link in links)
            {
                var set = string.Join(", ", link.Columns.Split(',').Select(c => $"{c} = NULL"));
                await Execute(conn, tx.GetDbTransaction(), $"""UPDATE "{link.Table}" SET {set}""", token);
                await Execute(conn, tx.GetDbTransaction(), $"""ALTER TABLE "{link.Table}" DROP CONSTRAINT "{link.Name}" """, token);
            }

            await Execute(conn, tx.GetDbTransaction(), $"TRUNCATE {string.Join(", ", truncate.Select(t => $"\"{t}\""))} RESTART IDENTITY", token);

            foreach (var link in links)
            {
                await Execute(conn, tx.GetDbTransaction(), $"""ALTER TABLE "{link.Table}" ADD CONSTRAINT "{link.Name}" {link.Definition}""", token);
            }

            await tx.CommitAsync(token);
        }, ct);

        var production = await db.Deployments.AsNoTracking()
            .Where(d => d.Status == DeploymentStatus.Succeeded
                && db.Environments.Any(e => e.Id == d.EnvironmentId && e.Name == EnvironmentNames.Production)
                && db.DeploymentVerifications.Any(v => v.DeploymentId == d.Id && v.Result == VerificationResultKind.Passed))
            .OrderByDescending(d => d.StartedAt)
            .Select(d => new { d.ImageTag, d.Version })
            .FirstOrDefaultAsync(ct);

        LogReset(logger, truncate.Length, string.Join(", ", keep), production?.Version ?? "(none)", null);
        return new DemoResetResult(truncate, production?.ImageTag, production?.Version);
    }

    private static DbCommand Command(DbConnection conn, DbTransaction tx, string sql)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void Add(DbCommand cmd, string name, string[] value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    private static async Task Execute(DbConnection conn, DbTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, sql);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static readonly Action<ILogger, int, string, string, Exception?> LogReset = LoggerMessage.Define<int, string, string>(
        LogLevel.Information, new EventId(2001, "DemoReset"),
        "Demo reset: truncated {Count} tables; kept {Kept}; last verified production version {Version}");
}
