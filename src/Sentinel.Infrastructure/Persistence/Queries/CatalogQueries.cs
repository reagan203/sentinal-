using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence.Queries;

/// <summary>Projects, services, repositories, detection rules and environments: reads plus FR-01 registration.</summary>
public sealed class CatalogQueries(IDbContextFactory<SentinelDbContext> contexts, IClock clock)
{
    public async Task<Paged<ProjectDto>> ListProjectsAsync(int page, int pageSize, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var query = db.Projects.AsNoTracking();
        var total = await query.LongCountAsync(ct);
        var items = await query.OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new ProjectDto(p.Id, p.Name, p.CreatedAt))
            .ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    public async Task<ProjectDetailDto> GetProjectAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var project = await db.Projects.AsNoTracking()
            .Include(p => p.Services).ThenInclude(s => s.Environments)
            .Include(p => p.Repositories)
            .AsSplitQuery()
            .SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Project", id);
        return new(project.Id, project.Name, project.CreatedAt,
            project.Services.OrderBy(s => s.Name).Select(ToDto).ToList(),
            project.Repositories.OrderBy(r => r.Owner).ThenBy(r => r.Name).Select(ToDto).ToList());
    }

    public async Task<ProjectDto> CreateProjectAsync(string name, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var project = new Project { Id = Guid.NewGuid(), Name = name.Trim(), CreatedAt = clock.UtcNow };
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);
        return new(project.Id, project.Name, project.CreatedAt);
    }

    /// <summary>
    /// Registers a service with the default detection rules, so it is watched from the start. The name must be free in
    /// every project: telemetry is matched on service.name alone, so two services with one name would share their data.
    /// </summary>
    public async Task<ServiceDto> CreateServiceAsync(Guid projectId, string name, string language, Guid? repositoryId,
        IReadOnlyList<(string Name, string BaseUrl, bool RequiresApproval)> environments, ServiceDelivery? delivery, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await EnsureProjectAsync(db, projectId, ct);
        var trimmed = name.Trim();
        if (await db.Services.AnyAsync(s => s.Name == trimmed, ct))
        {
            throw new ConflictException($"A service named '{trimmed}' is already registered.");
        }

        await EnsureRepositoryInProjectAsync(db, projectId, repositoryId, ct);
        var service = new Service
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Name = trimmed, Language = language.Trim(), RepositoryId = repositoryId, CreatedAt = clock.UtcNow,
            Delivery = delivery ?? new ServiceDelivery(),
        };
        foreach (var env in environments)
        {
            service.Environments.Add(new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = service.Id, Name = env.Name, BaseUrl = env.BaseUrl, RequiresApproval = env.RequiresApproval });
        }

        service.DetectionRules.AddRange(DetectionRuleDefaults.For(service.Id));
        db.Services.Add(service);
        await SaveUniqueAsync(db, $"A service named '{trimmed}' is already registered.", ct);
        return ToDto(service);
    }

    /// <summary>
    /// Changes what may change after registration. The name is fixed: telemetry, deployments and fingerprints use it.
    /// Environments in the list are added or updated by name; the others stay, because deployments refer to them.
    /// Delivery settings are replaced as a whole.
    /// </summary>
    public async Task<ServiceDto> UpdateServiceAsync(Guid id, string? language, Guid? repositoryId,
        IReadOnlyList<(string Name, string BaseUrl, bool RequiresApproval)> environments, ServiceDelivery? delivery, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await db.Services.Include(s => s.Environments).SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Service", id);
        await EnsureRepositoryInProjectAsync(db, service.ProjectId, repositoryId, ct);
        service.Language = language?.Trim() ?? service.Language;
        service.RepositoryId = repositoryId ?? service.RepositoryId;
        if (delivery is not null)
        {
            var current = service.Delivery;
            (current.CodePath, current.PatchFolders, current.SandboxImage, current.DatabaseConnectionName) =
                (delivery.CodePath, delivery.PatchFolders, delivery.SandboxImage, delivery.DatabaseConnectionName);
            (current.CiWorkflow, current.CdWorkflow, current.RollbackWorkflow) = (delivery.CiWorkflow, delivery.CdWorkflow, delivery.RollbackWorkflow);
        }

        foreach (var env in environments)
        {
            if (service.Environments.SingleOrDefault(e => e.Name == env.Name) is { } existing)
            {
                (existing.BaseUrl, existing.RequiresApproval) = (env.BaseUrl, env.RequiresApproval);
            }
            else
            {
                db.Environments.Add(new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = id, Name = env.Name, BaseUrl = env.BaseUrl, RequiresApproval = env.RequiresApproval });
            }
        }

        await SaveUniqueAsync(db, "The service's environments were changed at the same time; try again.", ct);
        return await GetServiceAsync(id, ct);
    }

    public async Task<RepositoryDto> ConnectRepositoryAsync(Guid projectId, string owner, string name, string? defaultBranch, long? installationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await EnsureProjectAsync(db, projectId, ct);
        var (ownerKey, nameKey) = (owner.Trim().ToLowerInvariant(), name.Trim().ToLowerInvariant()); // GitHub names ignore case
        if (await db.Repositories.AnyAsync(r => r.ProjectId == projectId && r.Owner.ToLower() == ownerKey && r.Name.ToLower() == nameKey, ct))
        {
            throw new ConflictException($"{owner.Trim()}/{name.Trim()} is already connected to this project.");
        }

        var repository = new Repository
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Provider = Repository.GitHubProvider, Owner = owner.Trim(), Name = name.Trim(),
            DefaultBranch = string.IsNullOrWhiteSpace(defaultBranch) ? Repository.UsualBranch : defaultBranch.Trim(), InstallationId = installationId,
        };
        db.Repositories.Add(repository);
        await db.SaveChangesAsync(ct);
        return ToDto(repository);
    }

    public async Task<RepositoryDto> GetRepositoryAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var repository = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Repository", id);
        return ToDto(repository);
    }

    /// <summary>Disconnects a repository. Services that used it fall back to the project's only remaining one.</summary>
    public async Task DisconnectRepositoryAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Repositories.Where(r => r.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            throw new NotFoundException("Repository", id);
        }
    }

    public async Task<ServiceDto> GetServiceAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var service = await db.Services.AsNoTracking().Include(s => s.Environments).SingleOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new NotFoundException("Service", id);
        return ToDto(service);
    }

    public async Task<IReadOnlyList<DetectionRuleDto>> ListRulesAsync(Guid serviceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct))
        {
            throw new NotFoundException("Service", serviceId);
        }

        return await db.DetectionRules.AsNoTracking().Where(r => r.ServiceId == serviceId).OrderBy(r => r.Kind)
            .Select(r => new DetectionRuleDto(r.Id, r.ServiceId, r.Kind, r.Threshold, r.MinRequests, r.Windows, r.Enabled))
            .ToListAsync(ct);
    }

    public async Task<DetectionRuleDto> UpdateRuleAsync(Guid serviceId, Guid ruleId, double? threshold, int? minRequests, int? windows, bool? enabled, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rule = await db.DetectionRules.SingleOrDefaultAsync(r => r.Id == ruleId && r.ServiceId == serviceId, ct)
            ?? throw new NotFoundException("DetectionRule", ruleId);
        rule.Threshold = threshold ?? rule.Threshold;
        rule.MinRequests = minRequests ?? rule.MinRequests;
        rule.Windows = windows ?? rule.Windows;
        rule.Enabled = enabled ?? rule.Enabled;
        await db.SaveChangesAsync(ct);
        return new(rule.Id, rule.ServiceId, rule.Kind, rule.Threshold, rule.MinRequests, rule.Windows, rule.Enabled);
    }

    /// <summary>Every environment with its latest successful deployment. Health is filled in by the caller.</summary>
    public async Task<IReadOnlyList<EnvironmentStatusDto>> ListEnvironmentsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await (
            from e in db.Environments.AsNoTracking()
            join s in db.Services.AsNoTracking() on e.ServiceId equals s.Id
            let last = db.Deployments.Where(d => d.EnvironmentId == e.Id && d.Status == DeploymentStatus.Succeeded)
                .OrderByDescending(d => d.StartedAt).FirstOrDefault()
            orderby s.Name, e.Name descending
            select new { e.Id, e.ServiceId, ServiceName = s.Name, e.Name, e.BaseUrl, e.RequiresApproval, Version = last == null ? null : last.Version,
                CommitSha = last == null ? null : last.CommitSha, DeployedAt = last == null ? (DateTimeOffset?)null : last.FinishedAt ?? last.StartedAt })
            .ToListAsync(ct);
        return rows.Select(r => new EnvironmentStatusDto(r.Id, r.ServiceId, r.ServiceName, r.Name, r.BaseUrl, r.RequiresApproval, r.Version,
            r.CommitSha, r.DeployedAt, HealthStatus.Unknown)).ToList();
    }

    private static async Task EnsureProjectAsync(SentinelDbContext db, Guid projectId, CancellationToken ct)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, ct))
        {
            throw new NotFoundException("Project", projectId);
        }
    }

    private static async Task EnsureRepositoryInProjectAsync(SentinelDbContext db, Guid projectId, Guid? repositoryId, CancellationToken ct)
    {
        if (repositoryId is { } id && !await db.Repositories.AnyAsync(r => r.Id == id && r.ProjectId == projectId, ct))
        {
            throw new NotFoundException("Repository", id);
        }
    }

    private static async Task SaveUniqueAsync(SentinelDbContext db, string conflict, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException(conflict);
        }
    }

    private static ServiceDto ToDto(Service s) =>
        new(s.Id, s.ProjectId, s.Name, s.Language, s.CreatedAt, s.RepositoryId,
            s.Environments.OrderByDescending(e => e.Name == EnvironmentNames.Staging).ThenBy(e => e.Name)
                .Select(e => new EnvironmentDto(e.Id, e.ServiceId, e.Name, e.BaseUrl, e.RequiresApproval)).ToList(),
            new ServiceDeliveryDto(s.Delivery.CodePath, s.Delivery.PatchFolders, s.Delivery.SandboxImage, s.Delivery.DatabaseConnectionName,
                s.Delivery.CiWorkflow, s.Delivery.CdWorkflow, s.Delivery.RollbackWorkflow, s.Delivery.Missing()));

    /// <summary>
    /// The repository with a service's code: the chosen one, or the project's only one. Null when there is none or the
    /// choice is unclear; callers then ask a human instead of guessing.
    /// </summary>
    public static async Task<Guid?> ResolveRepositoryAsync(SentinelDbContext db, Guid projectId, Guid? chosen, CancellationToken ct)
    {
        if (chosen is not null)
        {
            return chosen;
        }

        var candidates = await db.Repositories.AsNoTracking().Where(r => r.ProjectId == projectId).OrderBy(r => r.Id).Select(r => r.Id).Take(2).ToListAsync(ct);
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static RepositoryDto ToDto(Repository r) => new(r.Id, r.ProjectId, r.Provider, r.Owner, r.Name, r.DefaultBranch, r.InstallationId);
}

/// <summary>The request conflicts with current state (409 problem+json).</summary>
public sealed class ConflictException(string message) : Exception(message);
