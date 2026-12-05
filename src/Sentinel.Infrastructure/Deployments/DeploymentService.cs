using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.Infrastructure.Deployments;

/// <summary>
/// Deployments reported by the pipeline and the gate verdicts (PL-16, FR-04, FR-16, SRS 10.4 and 11.3).
/// Recording saves the row and the "deployment.recorded" job in one transaction, then publishes DeploymentRecorded.
/// A verdict other than Pending is stored once and served from the database afterwards, so it never flips.
/// </summary>
public sealed partial class DeploymentService(
    IDbContextFactory<SentinelDbContext> contexts,
    IEventPublisher events,
    IServiceProvider services,
    IClock clock,
    ILogger<DeploymentService> logger)
{
    public const string PipelineActor = "github-actions";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Records a deployment. Idempotent on (pipelineRunId, environment): a repeat returns the first deployment with
    /// <see cref="RecordedDeployment.Created"/> = false and publishes nothing. Throws NotFoundException for an
    /// unknown service, environment or remediation.
    /// </summary>
    public async Task<RecordedDeployment> RecordAsync(DeploymentReport report, string actor, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await ResolveServiceAsync(db, report.ServiceId!, ct);
        var environment = await db.Environments.AsNoTracking()
            .FirstOrDefaultAsync(e => e.ServiceId == service.Id && e.Name == report.Environment, ct)
            ?? throw new NotFoundException("Environment", $"{service.Name}/{report.Environment}");

        if (report.PipelineRunId is { } runId && await FindByRunAsync(db, runId, environment.Id, ct) is { } repeat)
        {
            return repeat;
        }

        Guid? incidentId = null;
        if (report.RemediationId is { } remediationId)
        {
            incidentId = await db.Remediations.AsNoTracking().Where(r => r.Id == remediationId).Select(r => (Guid?)r.IncidentId).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("Remediation", remediationId);
        }

        var now = clock.UtcNow;
        var deployment = new Deployment
        {
            Id = Guid.NewGuid(),
            ServiceId = service.Id,
            EnvironmentId = environment.Id,
            Version = report.Version!,
            CommitSha = report.CommitSha!.ToLowerInvariant(),
            ImageTag = report.ImageTag!,
            Type = report.Type!.Value,
            Status = DeploymentStatus.Succeeded, // the pipeline reports after the deploy and smoke steps passed
            TriggeredBy = report.PipelineRunId is { } run ? $"{actor}#{run}" : actor,
            StartedAt = now,
            FinishedAt = now,
        };

        var strategy = db.Database.CreateExecutionStrategy();
        var stored = await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var entry = db.Deployments.Add(deployment);
            entry.Property(DeploymentConfiguration.ExternalRunIdColumn).CurrentValue = report.PipelineRunId;
            entry.Property(DeploymentConfiguration.RemediationIdColumn).CurrentValue = report.RemediationId;
            try
            {
                await db.SaveChangesAsync(token);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return false; // a concurrent report of the same run and environment won
            }

            var job = new PendingJob(Guid.NewGuid(), DeploymentJobKinds.Recorded, null, JsonSerializer.Serialize(new { deploymentId = deployment.Id }),
                null, Activity.Current is { IdFormat: ActivityIdFormat.W3C } a ? a.Id : null);
            await JobQueue.InsertAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), job, token);
            await tx.CommitAsync(token);
            return true;
        }, ct);

        if (!stored)
        {
            await using var fresh = await contexts.CreateDbContextAsync(ct);
            return await FindByRunAsync(fresh, report.PipelineRunId!.Value, environment.Id, ct)
                ?? throw new InvalidOperationException("Unique violation on Deployments without a matching row.");
        }

        LogRecorded(logger, deployment.Id, service.Name, environment.Name, deployment.Version, deployment.Type);

        // State first, then the event (CLAUDE.md). IncidentEvents needs an incident, so only linked deployments get one.
        if (incidentId is { } incident)
        {
            var payload = JsonSerializer.Serialize(new
            {
                deploymentId = deployment.Id,
                environment = environment.Name,
                version = Truncate(deployment.Version, 500),
                commitSha = deployment.CommitSha,
                type = deployment.Type.ToString(),
            });
            await events.PublishAsync(new IncidentEvent { IncidentId = incident, Type = IncidentEventTypes.DeploymentRecorded, Payload = payload }, ct);
        }

        return new RecordedDeployment(ToDto(deployment, environment.Name), true, incidentId);
    }

    public async Task<DeploymentDto> GetAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await Project(db.Deployments.AsNoTracking().Where(d => d.Id == id), db).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Deployment", id);
    }

    /// <summary>Newest first, at most 100 (the Deployments screen shows recent history).</summary>
    public async Task<IReadOnlyList<DeploymentDto>> ListAsync(Guid serviceId, string? environment, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct))
        {
            throw new NotFoundException("Service", serviceId);
        }

        var query = db.Deployments.AsNoTracking().Where(d => d.ServiceId == serviceId);
        if (environment is not null)
        {
            query = query.Where(d => db.Environments.Any(e => e.Id == d.EnvironmentId && e.Name == environment));
        }

        return await Project(query.OrderByDescending(d => d.StartedAt).Take(100), db).ToListAsync(ct);
    }

    /// <summary>
    /// The gate verdict. A stored verdict wins; otherwise the verifier decides, and a verdict other than Pending is
    /// inserted once (unique per deployment) and the stored row is returned, so concurrent polls agree.
    /// </summary>
    public async Task<VerificationDto> GetVerificationAsync(Guid deploymentId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await ReadVerdictAsync(db, deploymentId, ct) is { } stored)
        {
            return stored;
        }

        if (!await db.Deployments.AnyAsync(d => d.Id == deploymentId, ct))
        {
            throw new NotFoundException("Deployment", deploymentId);
        }

        var verifier = services.GetService<IDeploymentVerifier>()
            ?? throw new InvalidOperationException("No IDeploymentVerifier is registered. Set Sentinel:Adapters:Verifier = Fake until Dev 2's verifier (AI-12) is registered.");
        var result = await verifier.VerifyAsync(deploymentId, ct);
        var now = clock.UtcNow;
        if (result.Result == VerificationResultKind.Pending)
        {
            return new VerificationDto(deploymentId, result.Result, GoldenSignalsDto.From(result.Baseline), GoldenSignalsDto.From(result.Post), result.Reason, now);
        }

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "DeploymentVerifications" ("Id", "DeploymentId", "Baseline", "Post", "Result", "Reason", "CheckedAt")
            VALUES ({Guid.NewGuid()}, {deploymentId}, CAST({JsonSerializer.Serialize(result.Baseline, Json)} AS jsonb),
                    CAST({JsonSerializer.Serialize(result.Post, Json)} AS jsonb), {result.Result.ToString()}, {Truncate(result.Reason, 1000)}, {now})
            ON CONFLICT ("DeploymentId") WHERE "Result" <> 'Pending' DO NOTHING
            """, ct);

        var verdict = await ReadVerdictAsync(db, deploymentId, ct) ?? throw new InvalidOperationException("Verdict was not stored.");
        if (inserted > 0)
        {
            PlatformMetrics.GateVerdict(verdict.Result.ToString()); // once per deployment, like the stored verdict
        }

        LogVerdict(logger, deploymentId, verdict.Result);
        return verdict;
    }

    private static async Task<Service> ResolveServiceAsync(SentinelDbContext db, string serviceId, CancellationToken ct)
    {
        if (Guid.TryParse(serviceId, out var id))
        {
            return await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Service", serviceId);
        }

        var matches = await db.Services.AsNoTracking().Where(s => s.Name == serviceId).OrderBy(s => s.CreatedAt).Take(2).ToListAsync(ct);
        return matches.Count switch
        {
            0 => throw new NotFoundException("Service", serviceId),
            1 => matches[0],
            _ => throw new ConflictException($"More than one service is named '{serviceId}'; report its uuid instead."),
        };
    }

    private static async Task<RecordedDeployment?> FindByRunAsync(SentinelDbContext db, long runId, Guid environmentId, CancellationToken ct)
    {
        var dto = await Project(db.Deployments.AsNoTracking().Where(d =>
            EF.Property<long?>(d, DeploymentConfiguration.ExternalRunIdColumn) == runId && d.EnvironmentId == environmentId), db).FirstOrDefaultAsync(ct);
        return dto is null ? null : new RecordedDeployment(dto, false, null);
    }

    private static IQueryable<DeploymentDto> Project(IQueryable<Deployment> query, SentinelDbContext db) =>
        from d in query
        join e in db.Environments on d.EnvironmentId equals e.Id
        select new DeploymentDto(d.Id, d.ServiceId, d.EnvironmentId, e.Name, d.Version, d.CommitSha, d.ImageTag, d.Type, d.Status, d.TriggeredBy,
            d.StartedAt, d.FinishedAt);

    private static async Task<VerificationDto?> ReadVerdictAsync(SentinelDbContext db, Guid deploymentId, CancellationToken ct)
    {
        var row = await db.DeploymentVerifications.AsNoTracking()
            .Where(v => v.DeploymentId == deploymentId && v.Result != VerificationResultKind.Pending)
            .OrderBy(v => v.CheckedAt).FirstOrDefaultAsync(ct);
        return row is null
            ? null
            : new VerificationDto(row.DeploymentId, row.Result, GoldenSignalsDto.From(Signals(row.Baseline)), GoldenSignalsDto.From(Signals(row.Post)),
                row.Reason, row.CheckedAt);
    }

    private static Dictionary<string, double> Signals(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, double>>(string.IsNullOrWhiteSpace(json) ? "{}" : json, Json) ?? [];

    private static DeploymentDto ToDto(Deployment d, string environment) =>
        new(d.Id, d.ServiceId, d.EnvironmentId, environment, d.Version, d.CommitSha, d.ImageTag, d.Type, d.Status, d.TriggeredBy, d.StartedAt, d.FinishedAt);

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;

    [LoggerMessage(Level = LogLevel.Information, Message = "Deployment {DeploymentId} recorded: {Service} {Environment} {Version} ({Type})")]
    private static partial void LogRecorded(ILogger logger, Guid deploymentId, string service, string environment, string version, DeploymentType type);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deployment {DeploymentId} verdict stored: {Result}")]
    private static partial void LogVerdict(ILogger logger, Guid deploymentId, VerificationResultKind result);
}
