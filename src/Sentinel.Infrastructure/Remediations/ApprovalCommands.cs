using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.GitHub;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Configurations;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Infrastructure.Pipeline;

namespace Sentinel.Infrastructure.Remediations;

/// <summary>
/// Human decisions (PL-18, FR-13, FR-19, SRS 6 invariants). Every guard runs here, never in the UI:
/// <list type="bullet">
/// <item>approve and reject need the incident in AwaitingApproval, the latest attempt, and a Passed latest validation;</item>
/// <item>one decision per remediation, enforced by a unique index plus a row lock on the incident, so a double click
/// or two racing approvers produce exactly one Approvals row;</item>
/// <item>a rollback only ever targets a deployment whose verdict is Passed, and dispatches once per rollback id (O1).</item>
/// </list>
/// The decision, the remediation status and the approval.recorded job are written in one transaction; the event is
/// published after the commit; the worker then dispatches (rollbacks) and calls IOrchestrator.OnApprovalAsync.
/// </summary>
public sealed class ApprovalCommands(
    IDbContextFactory<SentinelDbContext> contexts,
    IEventPublisher events,
    IncidentCommands incidents,
    IClock clock)
{
    public const int MinRejectReasonLength = 10;

    /// <summary>A branch has one pull request; a few rows are read in case an older one is unreadable.</summary>
    private const int PullRequestsPerBranch = 5;
    public static readonly TimeSpan IdempotencyWindow = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ApprovalDto> ApproveAsync(Guid remediationId, Guid userId, string? comment, string? idempotencyKey, CancellationToken ct)
    {
        var httpKey = idempotencyKey is { Length: > 0 } k ? $"http:approve:{remediationId}:{userId}:{k}" : null;
        if (httpKey is not null && await ReadReplayAsync(httpKey, ct) is { } replay)
        {
            return replay; // UI-T26: a double click with the same Idempotency-Key gets the first answer
        }

        var approval = await DecideAsync(remediationId, userId, ApprovalDecision.Approved, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), ct);
        if (httpKey is not null)
        {
            await SaveReplayAsync(httpKey, approval, ct);
        }

        return approval;
    }

    public Task<ApprovalDto> RejectAsync(Guid remediationId, Guid userId, string reason, CancellationToken ct) =>
        DecideAsync(remediationId, userId, ApprovalDecision.Rejected, reason.Trim(), ct);

    /// <summary>The fix PR (from the gateway's intent record for the branch) and the remediation's runs, oldest first.</summary>
    public async Task<RemediationPipelineDto> PipelineAsync(Guid remediationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var remediation = await db.Remediations.AsNoTracking().Where(r => r.Id == remediationId).Select(r => new { r.Id, r.BranchName }).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Remediation", remediationId);

        PullRequestDto? pr = null;
        if (remediation.BranchName is { } branch)
        {
            var branchJson = JsonSerializer.Serialize(new { branch });
            var stored = await db.IdempotencyKeys.AsNoTracking()
                .Where(k => k.Operation == GitHubPipelineGateway.OpenPullRequestOperation && EF.Functions.JsonContains(k.Result, branchJson))
                .OrderByDescending(k => k.CreatedAt).Select(k => k.Result).Take(PullRequestsPerBranch).ToListAsync(ct);
            pr = stored.Select(ParsePullRequest).FirstOrDefault(p => p is not null && p.Branch == branch);
        }

        var runs = await db.PipelineRuns.AsNoTracking().Where(r => r.RemediationId == remediationId)
            .OrderBy(r => r.StartedAt == null).ThenBy(r => r.StartedAt).ThenBy(r => r.Workflow).ThenBy(r => r.Job)
            .Select(r => new PipelineRunDto(r.Id, r.ExternalRunId, r.Workflow, r.Job, r.Status, r.Conclusion, r.Url, r.StartedAt, r.CompletedAt))
            .ToListAsync(ct);
        return new RemediationPipelineDto(remediationId, pr, runs);
    }

    /// <summary>
    /// Proposes a rollback (FR-19): the newest deployment in that environment whose verdict is Passed and whose version
    /// differs from the current one (or the requested version, which must also be verified). Never an unverified target.
    /// Does not dispatch. The rollback is a Kind = Rollback remediation on the service's open incident, or on a new
    /// incident when none is open, so it appears on a timeline.
    /// </summary>
    public async Task<RollbackDto> ProposeRollbackAsync(Guid serviceId, RollbackRequest request, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await db.Services.AsNoTracking().Where(s => s.Id == serviceId).Select(s => new { s.Id, s.Name, s.Delivery.RollbackWorkflow }).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Service", serviceId);
        if (service.RollbackWorkflow is null)
        {
            throw new InvalidStateException($"{service.Name} has no rollback workflow; set one on the Services page first.", null);
        }

        var environment = await db.Environments.AsNoTracking().FirstOrDefaultAsync(e => e.ServiceId == serviceId && e.Name == request.Environment, ct)
            ?? throw new NotFoundException("Environment", $"{service.Name}/{request.Environment}");

        var history = db.Deployments.AsNoTracking().Where(d => d.EnvironmentId == environment.Id && d.Status == DeploymentStatus.Succeeded);
        var current = await history.OrderByDescending(d => d.StartedAt).Select(d => d.Version).FirstOrDefaultAsync(ct);
        var verified = history.Where(d => d.Version != current
            && db.DeploymentVerifications.Any(v => v.DeploymentId == d.Id && v.Result == VerificationResultKind.Passed));
        if (!string.IsNullOrWhiteSpace(request.TargetVersion))
        {
            verified = verified.Where(d => d.Version == request.TargetVersion);
        }

        var target = await verified.OrderByDescending(d => d.StartedAt).FirstOrDefaultAsync(ct)
            ?? throw new InvalidStateException(string.IsNullOrWhiteSpace(request.TargetVersion)
                ? $"No verified version to roll back to in {environment.Name} (current {current ?? "none"})."
                : $"Version {request.TargetVersion} has no Passed verification in {environment.Name}, or it is the current version.", current);

        if (await db.Remediations.AnyAsync(r => r.Kind == RemediationKind.Rollback && r.Status == RemediationStatus.Proposed
                && EF.Property<string?>(r, RemediationConfiguration.RollbackEnvironmentColumn) == environment.Name
                && db.Incidents.Any(i => i.Id == r.IncidentId && i.ServiceId == serviceId && i.State != IncidentState.Closed), ct))
        {
            throw new InvalidStateException($"A rollback of {environment.Name} is already waiting for a decision; approve or reject it first.", nameof(RemediationStatus.Proposed));
        }

        var incidentId = await db.Incidents.AsNoTracking()
            .Where(i => i.ServiceId == serviceId && i.State != IncidentState.Closed && i.State != IncidentState.Resolved)
            .OrderByDescending(i => i.StartedAt).Select(i => (Guid?)i.Id).FirstOrDefaultAsync(ct)
            ?? await incidents.CreateCoreAsync(serviceId, $"Rollback of {service.Name} {environment.Name} to {target.Version}", Severity.Medium, null, "rollback", ct);

        var now = clock.UtcNow;
        var rollback = new Remediation
        {
            Id = Guid.NewGuid(),
            IncidentId = incidentId,
            Kind = RemediationKind.Rollback,
            Diff = string.Empty,
            Explanation = request.Reason!.Trim(),
            Risks = $"Rolls {environment.Name} back from {current ?? "unknown"} to {target.Version} ({target.ImageTag}), the newest verified release.",
            Attempt = 1,
            Status = RemediationStatus.Proposed,
            CreatedAt = now,
        };
        var entry = db.Remediations.Add(rollback);
        entry.Property(RemediationConfiguration.RollbackEnvironmentColumn).CurrentValue = environment.Name;
        entry.Property(RemediationConfiguration.RollbackTargetDeploymentIdColumn).CurrentValue = target.Id;
        await db.SaveChangesAsync(ct);

        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = incidentId, Type = IncidentEventTypes.ApprovalRequired, Payload = JsonSerializer.Serialize(new { rollbackId = rollback.Id }),
        }, ct);
        return await GetRollbackAsync(rollback.Id, ct);
    }

    /// <summary>Approves a proposed rollback once; the worker dispatches rollback.yml with key "rollback:{id}" (O1).</summary>
    public async Task<RollbackDto> ApproveRollbackAsync(Guid rollbackId, Guid userId, CancellationToken ct)
    {
        await DecideAsync(rollbackId, userId, ApprovalDecision.Approved, null, ct, RemediationKind.Rollback);
        return await GetRollbackAsync(rollbackId, ct);
    }

    /// <summary>Turns a proposed rollback down, once. Nothing is dispatched; a new one can be proposed afterwards.</summary>
    public async Task<RollbackDto> RejectRollbackAsync(Guid rollbackId, Guid userId, string reason, CancellationToken ct)
    {
        await DecideAsync(rollbackId, userId, ApprovalDecision.Rejected, reason.Trim(), ct, RemediationKind.Rollback);
        return await GetRollbackAsync(rollbackId, ct);
    }

    public async Task<RollbackDto> GetRollbackAsync(Guid rollbackId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await RollbackReads.LoadAsync(db, [rollbackId], ct)).GetValueOrDefault(rollbackId) ?? throw new NotFoundException("Rollback", rollbackId);
    }

    /// <summary>
    /// Worker side of an approved rollback: dispatches rollback.yml (idempotent on "rollback:{id}"), records the
    /// dispatch time and publishes RollbackTriggered once. Safe to run again.
    /// </summary>
    public async Task DispatchRollbackAsync(Guid rollbackId, IPipelineGateway gateway, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await (
            from r in db.Remediations
            where r.Id == rollbackId && r.Kind == RemediationKind.Rollback && r.Status == RemediationStatus.Approved
            join i in db.Incidents on r.IncidentId equals i.Id
            join d in db.Deployments on EF.Property<Guid?>(r, RemediationConfiguration.RollbackTargetDeploymentIdColumn) equals (Guid?)d.Id
            join s in db.Services on i.ServiceId equals s.Id
            select new
            {
                s.ProjectId, s.RepositoryId, s.Delivery.RollbackWorkflow, ServiceName = s.Name,
                r.IncidentId, i.Key, TargetId = d.Id, d.Version, d.ImageTag,
                Environment = EF.Property<string?>(r, RemediationConfiguration.RollbackEnvironmentColumn),
                DispatchedAt = EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn),
            }).FirstOrDefaultAsync(ct);
        if (row is null || row.DispatchedAt is not null)
        {
            return;
        }

        var workflow = row.RollbackWorkflow ?? throw new InvalidOperationException($"{row.ServiceName} has no rollback workflow.");
        var repository = await CatalogQueries.ResolveRepositoryAsync(db, row.ProjectId, row.RepositoryId, ct);
        var claimed = await db.Remediations
            .Where(r => r.Id == rollbackId && EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn) == null)
            .ExecuteUpdateAsync(u => u.SetProperty(r => EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn), clock.UtcNow), ct);
        if (claimed != 1)
        {
            return;
        }

        var tag = row.ImageTag.Contains(':', StringComparison.Ordinal) ? row.ImageTag[(row.ImageTag.LastIndexOf(':') + 1)..] : row.ImageTag;
        try
        {
            await gateway.DispatchWorkflowAsync(repository?.ToString(), workflow, new Dictionary<string, string>
            {
                ["image_tag"] = tag,
                ["environment"] = row.Environment ?? EnvironmentNames.Production,
                ["incident_key"] = row.Key,
                ["idempotency_key"] = $"{GitHubPayloadParser.RollbackKeyPrefix}{rollbackId}",
            }, ct);
        }
        catch
        {
            await db.Remediations.Where(r => r.Id == rollbackId)
                .ExecuteUpdateAsync(u => u.SetProperty(r => EF.Property<DateTimeOffset?>(r, RemediationConfiguration.RollbackDispatchedAtColumn), (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }

        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = row.IncidentId, Type = IncidentEventTypes.RollbackTriggered,
            Payload = JsonSerializer.Serialize(new { deploymentId = row.TargetId, targetVersion = row.Version }),
        }, ct);
    }

    private async Task<ApprovalDto> DecideAsync(Guid remediationId, Guid userId, ApprovalDecision decision, string? reason, CancellationToken ct,
        RemediationKind kind = RemediationKind.CodePatch)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var remediation = await db.Remediations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == remediationId && r.Kind == kind, ct)
            ?? throw new NotFoundException(kind == RemediationKind.Rollback ? "Rollback" : "Remediation", remediationId);
        await EnsureDecidableAsync(db, remediation, ct);

        var approval = new Approval
        {
            Id = Guid.NewGuid(), RemediationId = remediationId, UserId = userId, Decision = decision, Reason = reason, CreatedAt = clock.UtcNow,
        };
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            var transaction = (NpgsqlTransaction)tx.GetDbTransaction();

            // Lock the incident row and re-check its state inside the transaction: a racing decision or an
            // orchestrator transition after our first read is seen here (deep-end O2).
            await using (var lockCmd = new NpgsqlCommand("""SELECT "State" FROM "Incidents" WHERE "Id" = @id FOR UPDATE""", connection, transaction))
            {
                lockCmd.Parameters.AddWithValue("id", remediation.IncidentId);
                var state = (string?)await lockCmd.ExecuteScalarAsync(token);
                if (kind == RemediationKind.CodePatch && state != nameof(IncidentState.AwaitingApproval))
                {
                    throw new InvalidStateException($"The incident is {state}, not AwaitingApproval.", state);
                }
            }

            db.Approvals.Add(approval);
            try
            {
                await db.SaveChangesAsync(token);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                throw new InvalidStateException("This remediation already has a decision.", remediation.Status.ToString());
            }

            // A code patch's status belongs to the orchestrator: it checks Validated + a passed run, then moves the
            // status and the incident together (OnApprovalAsync). Setting it here made it refuse every approval.
            // A rollback's status belongs here: it is the dispatch gate (DispatchRollbackAsync). The orchestrator only moves
            // the incident to RollingBack afterwards.
            if (kind == RemediationKind.Rollback)
            {
                var newStatus = decision == ApprovalDecision.Approved ? RemediationStatus.Approved : RemediationStatus.Rejected;
                var updated = await db.Remediations.Where(r => r.Id == remediationId && r.Status == remediation.Status)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, newStatus), token);
                if (updated == 0)
                {
                    throw new InvalidStateException("The remediation changed while deciding.", null);
                }
            }

            await JobQueue.InsertAsync(connection, transaction, new PendingJob(Guid.NewGuid(), RemediationJobKinds.ApprovalRecorded, null,
                JsonSerializer.Serialize(new { remediationId, decision = decision.ToString(), kind = kind.ToString() }), null, null), token);
            await tx.CommitAsync(token);
        }, ct);

        await events.PublishAsync(new IncidentEvent
        {
            IncidentId = remediation.IncidentId,
            Type = IncidentEventTypes.ApprovalRecorded,
            Payload = JsonSerializer.Serialize(new
            {
                approvalId = approval.Id, decision = decision.ToString(), userId, reason = reason?.Truncate(FieldLimits.EventText),
            }),
        }, ct);
        return ToDto(approval);
    }

    /// <summary>The server-side guards of SRS 6. Throws InvalidStateException (409) with the state that blocks it.</summary>
    private static async Task EnsureDecidableAsync(SentinelDbContext db, Remediation remediation, CancellationToken ct)
    {
        if (await db.Approvals.AnyAsync(a => a.RemediationId == remediation.Id, ct))
        {
            throw new InvalidStateException("This remediation already has a decision.", remediation.Status.ToString());
        }

        if (remediation.Kind == RemediationKind.Rollback)
        {
            if (remediation.Status != RemediationStatus.Proposed)
            {
                throw new InvalidStateException($"The rollback is {remediation.Status}, not Proposed.", remediation.Status.ToString());
            }

            return;
        }

        var state = await db.Incidents.Where(i => i.Id == remediation.IncidentId).Select(i => i.State).SingleAsync(ct);
        if (state != IncidentState.AwaitingApproval)
        {
            throw new InvalidStateException($"The incident is {state}, not AwaitingApproval.", state.ToString());
        }

        var latestAttempt = await db.Remediations.Where(r => r.IncidentId == remediation.IncidentId && r.Kind == RemediationKind.CodePatch)
            .MaxAsync(r => r.Attempt, ct);
        if (remediation.Attempt != latestAttempt || remediation.Status is RemediationStatus.Superseded)
        {
            throw new InvalidStateException($"Attempt {remediation.Attempt} is not the latest attempt ({latestAttempt}).", state.ToString());
        }

        var latestValidation = await db.ValidationRuns.Where(v => v.RemediationId == remediation.Id)
            .OrderByDescending(v => v.ExecutedAt).Select(v => (ValidationOutcome?)v.Outcome).FirstOrDefaultAsync(ct);
        if (latestValidation != ValidationOutcome.Passed)
        {
            // SRS invariant: no path to Approved without ValidationCompleted = Passed.
            throw new InvalidStateException($"The latest sandbox validation is {latestValidation?.ToString() ?? "missing"}, not Passed.", state.ToString());
        }
    }

    private async Task<ApprovalDto?> ReadReplayAsync(string key, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var since = clock.UtcNow - IdempotencyWindow;
        var row = await db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Key == key && k.CreatedAt >= since, ct);
        return row is null ? null : JsonSerializer.Deserialize<ApprovalDto>(row.Result, Json);
    }

    private async Task SaveReplayAsync(string key, ApprovalDto approval, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "IdempotencyKeys" ("Key", "Operation", "Result", "CreatedAt")
            VALUES ({key}, 'ApproveRemediation', CAST({JsonSerializer.Serialize(approval, Json)} AS jsonb), {clock.UtcNow})
            ON CONFLICT ("Key") DO UPDATE SET "Result" = EXCLUDED."Result", "CreatedAt" = EXCLUDED."CreatedAt"
            """, ct);
    }

    private static PullRequestDto? ParsePullRequest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return r.TryGetProperty("number", out var n) && n.TryGetInt32(out var number)
            && r.TryGetProperty("url", out var url) && r.TryGetProperty("branch", out var branch) && r.TryGetProperty("headSha", out var sha)
            ? new PullRequestDto(number, url.GetString()!, branch.GetString()!, sha.GetString()!)
            : null;
    }

    private static ApprovalDto ToDto(Approval a) => new(a.Id, a.RemediationId, a.UserId, a.Decision, a.Reason, a.CreatedAt);
}
