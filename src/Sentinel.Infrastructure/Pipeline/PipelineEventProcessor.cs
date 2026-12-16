using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.Infrastructure.Pipeline;

/// <summary>What applying one observation did.</summary>
public enum ApplyOutcome
{
    /// <summary>Not a tracked workflow.</summary>
    Ignored,
    /// <summary>Same or older stage than the stored row (duplicate or out of order, deep-end O6).</summary>
    Unchanged,
    /// <summary>The row was created or moved forward.</summary>
    Changed,
}

/// <summary>
/// Turns webhook deliveries and poll results into PipelineRuns rows (PL-15, FR-15, deep-end O6/O7).
/// <list type="bullet">
/// <item>Upsert by (ExternalRunId, Job); statuses only move forward: Queued &lt; InProgress &lt; Completed.</item>
/// <item>Links runs to a remediation by fix branch (CI) or by the fix PR's merge commit (CD).</item>
/// <item>State first, then on every real change: PipelineStageChanged (when the run belongs to an incident) and
/// IOrchestrator.OnPipelineEventAsync.</item>
/// </list>
/// </summary>
public sealed partial class PipelineEventProcessor(
    IDbContextFactory<SentinelDbContext> contexts,
    IEventPublisher events,
    IOrchestrator orchestrator,
    IOptions<PipelineOptions> options,
    IOptions<SentinelAdapterOptions> adapters,
    IClock clock,
    ILogger<PipelineEventProcessor> logger)
{
    /// <summary>True when the polling fallback can run: enabled, and the real gateway is configured.</summary>
    public bool PollingActive => options.Value.PollingEnabled && adapters.Value.Pipeline == AdapterMode.Real;

    /// <summary>Processes a stored delivery once. A delivery that is no longer Received is skipped (job retry).</summary>
    public async Task ProcessDeliveryAsync(string deliveryId, CancellationToken ct)
    {
        WebhookDelivery? delivery;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            delivery = await db.Set<WebhookDelivery>().AsNoTracking().SingleOrDefaultAsync(d => d.DeliveryId == deliveryId, ct);
        }

        if (delivery is null || delivery.Status != WebhookDeliveryStatus.Received)
        {
            LogSkipped(logger, deliveryId, delivery?.Status.ToString() ?? "missing");
            return;
        }

        var status = WebhookDeliveryStatus.Ignored;
        using (var doc = JsonDocument.Parse(delivery.RawBody))
        {
            foreach (var observation in GitHubPayloadParser.ParseRun(deliveryId, delivery.Event, doc.RootElement, delivery.ReceivedAt))
            {
                if (await ApplyAsync(observation, ct) != ApplyOutcome.Ignored)
                {
                    status = WebhookDeliveryStatus.Processed;
                }
            }

            if (GitHubPayloadParser.ParseMerged(deliveryId, delivery.Event, doc.RootElement, FixBranches.Prefix, delivery.ReceivedAt) is { } merged
                && await RecordMergeAsync(merged, ct))
            {
                status = WebhookDeliveryStatus.Processed;
            }

            if (GitHubPayloadParser.ParseAbandoned(deliveryId, delivery.Event, doc.RootElement, FixBranches.Prefix, delivery.ReceivedAt) is { } abandoned
                && await ReportAbandonedAsync(abandoned, ct))
            {
                status = WebhookDeliveryStatus.Processed;
            }
        }

        await using var done = await contexts.CreateDbContextAsync(ct);
        await done.Set<WebhookDelivery>().Where(d => d.DeliveryId == deliveryId && d.Status == WebhookDeliveryStatus.Received)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, status).SetProperty(d => d.ProcessedAt, clock.UtcNow), ct);
        LogProcessed(logger, deliveryId, delivery.Event, status.ToString());
    }

    /// <summary>Applies one observation. Shared by the webhook and polling paths.</summary>
    public async Task<ApplyOutcome> ApplyAsync(PipelineObservation o, CancellationToken ct)
    {
        if (o.RunId <= 0 || !await IsTrackedAsync(o, ct))
        {
            return ApplyOutcome.Ignored;
        }

        Guid rowId;
        Guid? remediationId;
        Guid? incidentId;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);

            var link = await FindRemediationAsync(connection, tx, o, ct);
            var startedAt = o.Status >= PipelineRunStatus.InProgress ? o.OccurredAt : (DateTimeOffset?)null;
            var completedAt = o.Status == PipelineRunStatus.Completed ? o.OccurredAt : (DateTimeOffset?)null;

            Guid? inserted;
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO "PipelineRuns" ("Id", "RemediationId", "ExternalRunId", "DeliveryId", "Workflow", "Job", "Status", "Conclusion", "Url", "StartedAt", "CompletedAt", "Repository", "Attempt")
                VALUES (gen_random_uuid(), @remediation, @run, @delivery, @workflow, @job, @status, @conclusion, @url, @started, @completed, @repository, @attempt)
                ON CONFLICT ("ExternalRunId", "Job") DO NOTHING
                RETURNING "Id"
                """, connection, tx))
            {
                Bind(insert, o, link?.RemediationId, startedAt, completedAt);
                inserted = await insert.ExecuteScalarAsync(ct) as Guid?;
            }

            if (inserted is { } id)
            {
                rowId = id;
                remediationId = link?.RemediationId;
                incidentId = link?.IncidentId;
            }
            else
            {
                PipelineRunStatus currentStatus;
                PipelineConclusion? currentConclusion;
                Guid? currentRemediation;
                string currentDelivery;
                int currentAttempt;
                await using (var select = new NpgsqlCommand(
                    """
                    SELECT "Id", "Status", "Conclusion", "RemediationId", "DeliveryId", "Attempt" FROM "PipelineRuns"
                    WHERE "ExternalRunId" = @run AND "Job" IS NOT DISTINCT FROM @job
                    FOR UPDATE
                    """, connection, tx))
                {
                    select.Parameters.AddWithValue("run", o.RunId);
                    select.Parameters.Add(new NpgsqlParameter("job", NpgsqlDbType.Varchar) { Value = (object?)o.Job ?? DBNull.Value });
                    await using var reader = await select.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct))
                    {
                        throw new InvalidOperationException($"PipelineRuns row for run {o.RunId} job {o.Job} vanished.");
                    }

                    rowId = reader.GetGuid(0);
                    currentStatus = Enum.Parse<PipelineRunStatus>(reader.GetString(1));
                    currentConclusion = reader.IsDBNull(2) ? null : Enum.Parse<PipelineConclusion>(reader.GetString(2));
                    currentRemediation = reader.IsDBNull(3) ? null : reader.GetGuid(3);
                    currentDelivery = reader.GetString(4);
                    currentAttempt = reader.GetInt32(5);
                }

                if (currentAttempt == o.Attempt && IsRedelivery(currentDelivery, currentStatus, currentConclusion, o))
                {
                    remediationId = currentRemediation ?? link?.RemediationId;
                    incidentId = remediationId == link?.RemediationId ? link?.IncidentId : await IncidentOfAsync(connection, tx, remediationId, ct);
                    await tx.CommitAsync(ct);
                    await NotifyAsync(o, rowId, remediationId, incidentId, ct);
                    return ApplyOutcome.Changed;
                }

                // "Re-run jobs" in GitHub keeps the run id and starts over: a higher attempt always moves on, a lower one never.
                if (o.Attempt < currentAttempt || (o.Attempt == currentAttempt && !MovesForward(currentStatus, currentConclusion, o.Status, o.Conclusion)))
                {
                    await tx.RollbackAsync(ct);
                    LogUnchanged(logger, o.RunId, o.Job ?? "-", currentStatus.ToString(), o.Status.ToString());
                    return ApplyOutcome.Unchanged;
                }

                remediationId = currentRemediation ?? link?.RemediationId;
                await using (var update = new NpgsqlCommand(
                    """
                    UPDATE "PipelineRuns" SET
                        "Status" = @status, "Conclusion" = @conclusion, "DeliveryId" = @delivery,
                        "Url" = CASE WHEN @url = '' THEN "Url" ELSE @url END,
                        "StartedAt" = CASE WHEN @attempt > "Attempt" THEN @started ELSE coalesce("StartedAt", @started) END,
                        "CompletedAt" = CASE WHEN @attempt > "Attempt" THEN @completed ELSE coalesce(@completed, "CompletedAt") END,
                        "Attempt" = @attempt, "Repository" = coalesce(@repository, "Repository"),
                        "RemediationId" = coalesce("RemediationId", @remediation)
                    WHERE "Id" = @id
                    """, connection, tx))
                {
                    Bind(update, o, link?.RemediationId, startedAt, completedAt);
                    update.Parameters.AddWithValue("id", rowId);
                    await update.ExecuteNonQueryAsync(ct);
                }

                incidentId = remediationId == link?.RemediationId ? link?.IncidentId : await IncidentOfAsync(connection, tx, remediationId, ct);
            }

            await tx.CommitAsync(ct);
        }

        LogChanged(logger, o.RunId, o.Workflow, o.Job ?? "-", o.Status.ToString(), o.Conclusion?.ToString() ?? "-");
        await NotifyAsync(o, rowId, remediationId, incidentId, ct);
        return ApplyOutcome.Changed;
    }

    internal static bool IsRedelivery(string storedDelivery, PipelineRunStatus storedStatus, PipelineConclusion? storedConclusion, PipelineObservation o) =>
        string.Equals(storedDelivery, o.DeliveryId.Truncate(FieldLimits.DeliveryId), StringComparison.Ordinal) && storedStatus == o.Status && storedConclusion == o.Conclusion;

    private async Task NotifyAsync(PipelineObservation o, Guid rowId, Guid? remediationId, Guid? incidentId, CancellationToken ct)
    {
        if (incidentId is { } incident)
        {
            var payload = JsonSerializer.Serialize(new
            {
                pipelineRunId = rowId,
                workflow = o.Workflow,
                job = o.Job,
                status = o.Status.ToString(),
                conclusion = o.Conclusion?.ToString(),
                url = o.Url.Truncate(FieldLimits.Url),
            });
            await events.PublishAsync(new IncidentEvent { IncidentId = incident, Type = IncidentEventTypes.PipelineStageChanged, Payload = payload }, ct);
        }

        await orchestrator.OnPipelineEventAsync(
            new PipelineEvent(o.DeliveryId, o.RunId, o.Workflow, o.Job, o.Status, o.Conclusion, o.Url, o.HeadBranch, remediationId, o.OccurredAt, o.Attempt), ct);

        if (o.Status != PipelineRunStatus.Completed)
        {
            await EnsurePollScheduledAsync(ct);
        }
    }

    /// <summary>
    /// Polling fallback (O7): refreshes every tracked run that is not completed through the gateway and feeds the
    /// results through <see cref="ApplyAsync"/>. Returns true while something is still not completed.
    /// </summary>
    public async Task<bool> PollAsync(IPipelineGateway gateway, CancellationToken ct)
    {
        if (!PollingActive)
        {
            return false;
        }

        var limits = options.Value;
        var oldest = clock.UtcNow - limits.PollGiveUpAfter;
        List<(long RunId, string? Repository)> runs;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            runs = (await Unfinished(db, oldest)
                    .GroupBy(r => r.ExternalRunId)
                    .Select(g => new { RunId = g.Key, Repository = g.Max(r => EF.Property<string?>(r, PipelineRunConfiguration.RepositoryColumn)) })
                    .OrderByDescending(r => r.RunId).Take(limits.PollBatchSize).ToListAsync(ct))
                .ConvertAll(r => (r.RunId, r.Repository));
        }

        foreach (var (runId, repository) in runs)
        {
            PipelineRunInfo info;
            try
            {
                info = await gateway.GetRunAsync(repository, runId, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException or NotFoundException)
            {
                LogPollFailed(logger, ex, runId);
                continue;
            }

            var now = clock.UtcNow;
            await ApplyAsync(Observation(info, null, info.Status, info.Conclusion, info.Url, now), ct);
            foreach (var job in info.Jobs)
            {
                await ApplyAsync(Observation(info, job.Name, job.Status, job.Conclusion, job.Url ?? info.Url, now), ct);
            }
        }

        await using var check = await contexts.CreateDbContextAsync(ct);
        return await Unfinished(check, oldest).AnyAsync(ct);
    }

    /// <summary>Tracked runs GitHub may still change. One that never started is always worth another look.</summary>
    private static IQueryable<PipelineRun> Unfinished(SentinelDbContext db, DateTimeOffset oldest) => db.Set<PipelineRun>().AsNoTracking()
        .Where(r => r.Status != PipelineRunStatus.Completed && r.ExternalRunId > 0 && (r.StartedAt == null || r.StartedAt > oldest));

    /// <summary>Makes sure one pipeline.poll chain exists while polling is active. Serialised across processes.</summary>
    public async Task EnsurePollScheduledAsync(CancellationToken ct)
    {
        if (!PollingActive)
        {
            return;
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT pg_advisory_xact_lock(hashtext('sentinel.pipeline.poll'));
            INSERT INTO "Jobs" ("Id", "Kind", "Status", "NotBefore", "FencingToken", "Attempts", "CreatedAt")
            SELECT gen_random_uuid(), @kind, 'Queued', now() + @interval, 0, 0, now()
            WHERE NOT EXISTS (SELECT 1 FROM "Jobs" WHERE "Kind" = @kind AND "Status" IN ('Queued', 'Running'));
            """, connection, tx);
        cmd.Parameters.AddWithValue("kind", PipelineJobKinds.PipelinePoll);
        cmd.Parameters.AddWithValue("interval", options.Value.PollInterval);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    internal static bool MovesForward(PipelineRunStatus current, PipelineConclusion? currentConclusion, PipelineRunStatus next, PipelineConclusion? nextConclusion)
    {
        if (next != current)
        {
            return next > current;
        }

        // Same stage: only a not-yet-completed row may change its conclusion (e.g. Queued → waiting for a reviewer).
        return current != PipelineRunStatus.Completed && nextConclusion != currentConclusion;
    }

    private static PipelineObservation Observation(PipelineRunInfo run, string? job, PipelineRunStatus status, PipelineConclusion? conclusion, string url, DateTimeOffset at) =>
        new($"poll:{run.RunId}:{run.Attempt}:{job ?? "-"}:{status}:{conclusion?.ToString() ?? "-"}", run.RunId, run.Workflow, job, status, conclusion, url, null, null, at, null, run.Attempt);

    /// <summary>
    /// Records a merged fix PR (MergeCommitSha, so CD runs on main link to the remediation) and tells the orchestrator.
    /// The webhook path reaches it through <see cref="ProcessDeliveryAsync"/>; the simulated pipeline calls it directly.
    /// Returns false when no remediation owns the branch.
    /// </summary>
    public Task<bool> ApplyMergeAsync(PullRequestMerged merged, CancellationToken ct) => RecordMergeAsync(merged, ct);

    private async Task<bool> RecordMergeAsync(PullRequestMerged merged, CancellationToken ct)
    {
        Guid? remediationId;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await connection.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                $"""
                UPDATE "Remediations" SET "MergeCommitSha" = @sha
                WHERE "Id" = (SELECT r."Id" FROM "Remediations" r WHERE r."BranchName" = @branch AND {SameRepository}
                              ORDER BY r."Attempt" DESC, r."CreatedAt" DESC LIMIT 1)
                RETURNING "Id"
                """, connection);
            cmd.Parameters.AddWithValue("sha", merged.MergeCommitSha);
            cmd.Parameters.AddWithValue("branch", merged.HeadBranch);
            BindRepository(cmd, merged.Repository);
            remediationId = await cmd.ExecuteScalarAsync(ct) as Guid?;
        }

        LogMerged(logger, merged.Number, merged.HeadBranch, remediationId?.ToString() ?? "none");
        if (remediationId is null)
        {
            return false;
        }

        await orchestrator.OnPipelineEventAsync(new PipelineEvent(merged.DeliveryId, 0, PipelineWorkflows.PullRequest, null,
            PipelineRunStatus.Completed, PipelineConclusion.Success, merged.Url, merged.HeadBranch, remediationId, merged.OccurredAt), ct);
        return true;
    }

    private async Task<bool> ReportAbandonedAsync(PullRequestAbandoned pr, CancellationToken ct)
    {
        Guid? remediationId;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await connection.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                $"""
                SELECT r."Id" FROM "Remediations" r WHERE r."BranchName" = @branch AND {SameRepository}
                ORDER BY r."Attempt" DESC, r."CreatedAt" DESC LIMIT 1
                """, connection);
            cmd.Parameters.AddWithValue("branch", pr.HeadBranch);
            BindRepository(cmd, pr.Repository);
            remediationId = await cmd.ExecuteScalarAsync(ct) as Guid?;
        }

        LogAbandoned(logger, pr.Number, pr.HeadBranch, remediationId?.ToString() ?? "none");
        if (remediationId is null)
        {
            return false;
        }

        await orchestrator.OnPipelineEventAsync(new PipelineEvent(pr.DeliveryId, 0, PipelineWorkflows.PullRequest, null,
            PipelineRunStatus.Completed, PipelineConclusion.Cancelled, pr.Url, pr.HeadBranch, remediationId, pr.OccurredAt), ct);
        return true;
    }

    /// <summary>A workflow some service names, one from the configuration, a rollback Sentinel started, or a run already stored.</summary>
    private async Task<bool> IsTrackedAsync(PipelineObservation o, CancellationToken ct)
    {
        if (o.RollbackId is not null || options.Value.Workflows.Contains(o.Workflow, StringComparer.Ordinal))
        {
            return true;
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Services.AnyAsync(s => s.Delivery.CiWorkflow == o.Workflow || s.Delivery.CdWorkflow == o.Workflow, ct)
            || await db.PipelineRuns.AnyAsync(r => r.ExternalRunId == o.RunId, ct);
    }

    /// <summary>
    /// Branch names and commits only count in the repository of the incident's own service: the App may be installed on
    /// others, and a branch there that happens to be called sentinel/fix-* must not move this incident. A source that
    /// names no repository (polling, the simulation) and a service without one are not checked.
    /// </summary>
    private const string SameRepository =
        """
        (@repository IS NULL
            OR NOT EXISTS (SELECT 1 FROM "Incidents" i JOIN "Services" s ON s."Id" = i."ServiceId" JOIN "Repositories" p
                ON p."Id" = s."RepositoryId" OR (s."RepositoryId" IS NULL AND p."ProjectId" = s."ProjectId") WHERE i."Id" = r."IncidentId")
            OR EXISTS (SELECT 1 FROM "Incidents" i JOIN "Services" s ON s."Id" = i."ServiceId" JOIN "Repositories" p
                ON p."Id" = s."RepositoryId" OR (s."RepositoryId" IS NULL AND p."ProjectId" = s."ProjectId")
                WHERE i."Id" = r."IncidentId" AND lower(p."Owner" || '/' || p."Name") = lower(@repository)))
        """;

    private static void BindRepository(NpgsqlCommand cmd, string? repository) =>
        cmd.Parameters.Add(new NpgsqlParameter("repository", NpgsqlDbType.Varchar) { Value = (object?)repository?.Truncate(FieldLimits.RepositoryFullName) ?? DBNull.Value });

    /// <summary>
    /// By another row of the same run (poll results carry nothing else, and a rollback's jobs run on the same commit as the
    /// fix), else by fix branch (CI), by the fix PR's merge commit (CD), or by the rollback that started the run.
    /// </summary>
    private static async Task<(Guid RemediationId, Guid IncidentId)?> FindRemediationAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, PipelineObservation o, CancellationToken ct)
    {
        var (runId, branch, sha) = (o.RunId, o.HeadBranch, o.HeadSha);
        await using var cmd = new NpgsqlCommand(
            $"""
            SELECT r."Id", r."IncidentId", 1 AS rank, r."Attempt", r."CreatedAt" FROM "Remediations" r
            WHERE ((@branch IS NOT NULL AND r."BranchName" = @branch) OR (@sha IS NOT NULL AND @rollback IS NULL AND r."MergeCommitSha" = @sha)
                OR (r."Id" = @rollback AND r."Kind" = 'Rollback')) AND {SameRepository}
            UNION ALL
            SELECT r."Id", r."IncidentId", 0 AS rank, r."Attempt", r."CreatedAt" FROM "Remediations" r
            WHERE r."Id" IN (SELECT "RemediationId" FROM "PipelineRuns" WHERE "ExternalRunId" = @run AND "RemediationId" IS NOT NULL)
            ORDER BY rank, "Attempt" DESC, "CreatedAt" DESC LIMIT 1
            """, connection, tx);
        cmd.Parameters.AddWithValue("run", runId);
        BindRepository(cmd, o.Repository);
        cmd.Parameters.Add(new NpgsqlParameter("rollback", NpgsqlDbType.Uuid) { Value = (object?)o.RollbackId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("branch", NpgsqlDbType.Varchar) { Value = (object?)branch ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("sha", NpgsqlDbType.Varchar) { Value = (object?)sha ?? DBNull.Value });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetGuid(1)) : null;
    }

    private static async Task<Guid?> IncidentOfAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid? remediationId, CancellationToken ct)
    {
        if (remediationId is null)
        {
            return null;
        }

        await using var cmd = new NpgsqlCommand("""SELECT "IncidentId" FROM "Remediations" WHERE "Id" = @id""", connection, tx);
        cmd.Parameters.AddWithValue("id", remediationId.Value);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }

    private static void Bind(NpgsqlCommand cmd, PipelineObservation o, Guid? remediationId, DateTimeOffset? startedAt, DateTimeOffset? completedAt)
    {
        BindRepository(cmd, o.Repository);
        cmd.Parameters.AddWithValue("attempt", o.Attempt);
        cmd.Parameters.Add(new NpgsqlParameter("remediation", NpgsqlDbType.Uuid) { Value = (object?)remediationId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("run", o.RunId);
        cmd.Parameters.AddWithValue("delivery", o.DeliveryId.Truncate(FieldLimits.DeliveryId));
        cmd.Parameters.AddWithValue("workflow", o.Workflow.Truncate(FieldLimits.Workflow));
        cmd.Parameters.Add(new NpgsqlParameter("job", NpgsqlDbType.Varchar) { Value = (object?)o.Job?.Truncate(FieldLimits.Workflow) ?? DBNull.Value });
        cmd.Parameters.AddWithValue("status", o.Status.ToString());
        cmd.Parameters.Add(new NpgsqlParameter("conclusion", NpgsqlDbType.Varchar) { Value = (object?)o.Conclusion?.ToString() ?? DBNull.Value });
        cmd.Parameters.AddWithValue("url", o.Url.Truncate(FieldLimits.Url));
        cmd.Parameters.Add(new NpgsqlParameter("started", NpgsqlDbType.TimestampTz) { Value = (object?)startedAt?.ToUniversalTime() ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("completed", NpgsqlDbType.TimestampTz) { Value = (object?)completedAt?.ToUniversalTime() ?? DBNull.Value });
    }


    [LoggerMessage(Level = LogLevel.Information, Message = "Pipeline {Workflow} run {RunId} job {Job} -> {Status} ({Conclusion})")]
    private static partial void LogChanged(ILogger logger, long runId, string workflow, string job, string status, string conclusion);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Pipeline run {RunId} job {Job} stays {Current}; ignored {Next} (duplicate or out of order)")]
    private static partial void LogUnchanged(ILogger logger, long runId, string job, string current, string next);

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook delivery {DeliveryId} ({Event}) {Status}")]
    private static partial void LogProcessed(ILogger logger, string deliveryId, string @event, string status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Webhook delivery {DeliveryId} skipped ({Status})")]
    private static partial void LogSkipped(ILogger logger, string deliveryId, string status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fix PR #{Number} on {Branch} merged; remediation {RemediationId}")]
    private static partial void LogMerged(ILogger logger, int number, string branch, string remediationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fix PR #{Number} on {Branch} closed without merging; remediation {RemediationId}")]
    private static partial void LogAbandoned(ILogger logger, int number, string branch, string remediationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Polling run {RunId} failed")]
    private static partial void LogPollFailed(ILogger logger, Exception ex, long runId);
}
