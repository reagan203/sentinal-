using Microsoft.EntityFrameworkCore;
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

    public async Task<ServiceDto> CreateServiceAsync(Guid projectId, string name, string language,
        IReadOnlyList<(string Name, string BaseUrl, bool RequiresApproval)> environments, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await EnsureProjectAsync(db, projectId, ct);
        if (await db.Services.AnyAsync(s => s.ProjectId == projectId && s.Name == name, ct))
        {
            throw new ConflictException($"Service '{name}' already exists in project {projectId}.");
        }

        var service = new Service { Id = Guid.NewGuid(), ProjectId = projectId, Name = name.Trim(), Language = language.Trim(), CreatedAt = clock.UtcNow };
        foreach (var env in environments)
        {
            service.Environments.Add(new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = service.Id, Name = env.Name, BaseUrl = env.BaseUrl, RequiresApproval = env.RequiresApproval });
        }

        db.Services.Add(service);
        await db.SaveChangesAsync(ct);
        return ToDto(service);
    }

    public async Task<RepositoryDto> ConnectRepositoryAsync(Guid projectId, string owner, string name, string? defaultBranch, long? installationId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await EnsureProjectAsync(db, projectId, ct);
        var repository = new Repository
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Provider = "github", Owner = owner.Trim(), Name = name.Trim(),
            DefaultBranch = string.IsNullOrWhiteSpace(defaultBranch) ? "main" : defaultBranch.Trim(), InstallationId = installationId,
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
    public async Task<IReadOnlyList<(EnvironmentStatusDto Status, string ServiceName)>> ListEnvironmentsAsync(CancellationToken ct)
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
        return rows.Select(r => (new EnvironmentStatusDto(r.Id, r.ServiceId, r.ServiceName, r.Name, r.BaseUrl, r.RequiresApproval, r.Version,
            r.CommitSha, r.DeployedAt, HealthStatus.Healthy), r.ServiceName)).ToList();
    }

    private static async Task EnsureProjectAsync(SentinelDbContext db, Guid projectId, CancellationToken ct)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, ct))
        {
            throw new NotFoundException("Project", projectId);
        }
    }

    private static ServiceDto ToDto(Service s) =>
        new(s.Id, s.ProjectId, s.Name, s.Language, s.CreatedAt,
            s.Environments.OrderByDescending(e => e.Name == "staging").ThenBy(e => e.Name)
                .Select(e => new EnvironmentDto(e.Id, e.ServiceId, e.Name, e.BaseUrl, e.RequiresApproval)).ToList());

    private static RepositoryDto ToDto(Repository r) => new(r.Id, r.ProjectId, r.Provider, r.Owner, r.Name, r.DefaultBranch, r.InstallationId);
}

/// <summary>The request conflicts with current state (409 problem+json).</summary>
public sealed class ConflictException(string message) : Exception(message);
