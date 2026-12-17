using Microsoft.EntityFrameworkCore;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.Infrastructure.Persistence;

/// <summary>EF Core context for the 20 SRS tables plus Jobs, WebhookDeliveries, IdempotencyKeys (PL-03), Settings and HostReports (PL-25).</summary>
public sealed class SentinelDbContext(DbContextOptions<SentinelDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<ServiceEnvironment> Environments => Set<ServiceEnvironment>();
    public DbSet<Repository> Repositories => Set<Repository>();
    public DbSet<DetectionRule> DetectionRules => Set<DetectionRule>();
    public DbSet<TelemetryLog> TelemetryLogs => Set<TelemetryLog>();
    public DbSet<TelemetrySpan> TelemetrySpans => Set<TelemetrySpan>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<IncidentEvent> IncidentEvents => Set<IncidentEvent>();
    public DbSet<EvidenceItem> Evidence => Set<EvidenceItem>();
    public DbSet<Investigation> Investigations => Set<Investigation>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<Remediation> Remediations => Set<Remediation>();
    public DbSet<ValidationRun> ValidationRuns => Set<ValidationRun>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<Deployment> Deployments => Set<Deployment>();
    public DbSet<PipelineRun> PipelineRuns => Set<PipelineRun>();
    public DbSet<DeploymentVerification> DeploymentVerifications => Set<DeploymentVerification>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<SavedSetting> Settings => Set<SavedSetting>();
    public DbSet<HostReport> HostReports => Set<HostReport>();

    /// <summary>The 25 table names, for tests and tooling.</summary>
    public static readonly IReadOnlyList<string> TableNames =
    [
        "Users", "Projects", "Services", "Environments", "Repositories", "DetectionRules", "TelemetryLogs",
        "TelemetrySpans", "Incidents", "IncidentEvents", "Evidence", "Investigations", "AgentRuns", "Findings",
        "Remediations", "ValidationRuns", "Approvals", "Deployments", "PipelineRuns", "DeploymentVerifications",
        "Jobs", "WebhookDeliveries", "IdempotencyKeys", "Settings", "HostReports",
    ];

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SentinelDbContext).Assembly);
}
