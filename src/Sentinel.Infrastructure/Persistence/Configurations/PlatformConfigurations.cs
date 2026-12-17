using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence.Entities;
using Sentinel.Infrastructure.Settings;

namespace Sentinel.Infrastructure.Persistence.Configurations;

internal sealed class TelemetryLogConfiguration : IEntityTypeConfiguration<TelemetryLog>
{
    public void Configure(EntityTypeBuilder<TelemetryLog> b)
    {
        b.ToTable("TelemetryLogs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseSerialColumn();
        b.Property(x => x.ServiceName).HasMaxLength(FieldLimits.ServiceName).IsRequired();
        b.Property(x => x.Environment).HasMaxLength(FieldLimits.TelemetryEnvironment).IsRequired();
        b.Property(x => x.Severity).HasMaxLength(FieldLimits.LogSeverity).IsRequired();
        b.Property(x => x.Body).HasColumnType("text").IsRequired();
        b.Property(x => x.TraceId).HasMaxLength(32);
        b.Property(x => x.SpanId).HasMaxLength(16);
        b.Property(x => x.Attributes).Jsonb();
        b.Property<NpgsqlTsVector>("BodyTsv")
            .HasComputedColumnSql("to_tsvector('simple', coalesce(\"Body\", ''))", stored: true);
        b.HasIndex("BodyTsv").HasMethod("GIN");
        b.HasIndex(x => new { x.ServiceName, x.Timestamp }).IsDescending(false, true);
        b.HasIndex(x => x.TraceId);
    }
}

internal sealed class TelemetrySpanConfiguration : IEntityTypeConfiguration<TelemetrySpan>
{
    public void Configure(EntityTypeBuilder<TelemetrySpan> b)
    {
        b.ToTable("TelemetrySpans");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseSerialColumn();
        b.Property(x => x.TraceId).HasMaxLength(32).IsRequired();
        b.Property(x => x.SpanId).HasMaxLength(16).IsRequired();
        b.Property(x => x.ParentSpanId).HasMaxLength(16);
        b.Property(x => x.ServiceName).HasMaxLength(FieldLimits.ServiceName).IsRequired();
        b.Property(x => x.Name).HasMaxLength(FieldLimits.SpanName).IsRequired();
        b.Property(x => x.Status).HasMaxLength(10).IsRequired();
        b.Property(x => x.Attributes).Jsonb();
        b.HasIndex(x => x.TraceId);
        b.HasIndex(x => new { x.ServiceName, x.StartTime }).IsDescending(false, true);
        b.HasIndex(x => new { x.ServiceName, x.DurationMs }).IsDescending(false, true);
    }
}

internal sealed class DeploymentConfiguration : IEntityTypeConfiguration<Deployment>
{
    /// <summary>PL-16: GitHub run id that reported the deployment (idempotency key with the environment). Shadow property.</summary>
    public const string ExternalRunIdColumn = "ExternalRunId";

    /// <summary>PL-16: remediation the deployment ships, when the pipeline reported one. Shadow property.</summary>
    public const string RemediationIdColumn = "RemediationId";

    public void Configure(EntityTypeBuilder<Deployment> b)
    {
        b.ToTable("Deployments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Version).HasMaxLength(FieldLimits.Version).IsRequired();
        b.Property(x => x.CommitSha).HasMaxLength(FieldLimits.CommitSha).IsRequired();
        b.Property(x => x.ImageTag).HasMaxLength(FieldLimits.ImageTag).IsRequired();
        b.Property(x => x.TriggeredBy).HasMaxLength(200).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Deployment, DeploymentType>("Deployments", nameof(Deployment.Type));
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Deployment, DeploymentStatus>("Deployments", nameof(Deployment.Status));
        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceEnvironment>().WithMany().HasForeignKey(x => x.EnvironmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ServiceId, x.EnvironmentId, x.StartedAt }).IsDescending(false, false, true);
        // Shadow properties keep the shared Domain entity unchanged (same approach as Remediations.MergeCommitSha).
        b.Property<long?>(ExternalRunIdColumn);
        b.HasIndex(ExternalRunIdColumn, nameof(Deployment.EnvironmentId)).IsUnique().HasFilter("\"ExternalRunId\" IS NOT NULL");
        b.Property<Guid?>(RemediationIdColumn);
        b.HasIndex(RemediationIdColumn);
        b.HasOne<Remediation>().WithMany().HasForeignKey(RemediationIdColumn).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PipelineRunConfiguration : IEntityTypeConfiguration<PipelineRun>
{
    /// <summary>PL-24: "owner/name" of the run, so polling asks the right repository. Shadow property.</summary>
    public const string RepositoryColumn = "Repository";

    /// <summary>PL-24: GitHub's run_attempt; "Re-run jobs" keeps the run id and raises it. Shadow property.</summary>
    public const string AttemptColumn = "Attempt";

    public void Configure(EntityTypeBuilder<PipelineRun> b)
    {
        b.ToTable("PipelineRuns");
        b.HasKey(x => x.Id);
        b.Property<string?>(RepositoryColumn).HasMaxLength(FieldLimits.RepositoryFullName);
        b.Property<int>(AttemptColumn).HasDefaultValue(1);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.DeliveryId).HasMaxLength(FieldLimits.DeliveryId).IsRequired();
        b.HasIndex(x => x.DeliveryId).IsUnique();
        b.Property(x => x.Workflow).HasMaxLength(FieldLimits.Workflow).IsRequired();
        b.Property(x => x.Job).HasMaxLength(FieldLimits.Workflow);
        b.Property(x => x.Url).HasMaxLength(FieldLimits.Url).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<PipelineRun, PipelineRunStatus>("PipelineRuns", nameof(PipelineRun.Status));
        b.Property(x => x.Conclusion).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<PipelineRun, PipelineConclusion>("PipelineRuns", nameof(PipelineRun.Conclusion), nullable: true);
        b.HasOne<Remediation>().WithMany().HasForeignKey(x => x.RemediationId).OnDelete(DeleteBehavior.SetNull);
        // PL-15: one row per (run, job); the workflow-level row has Job = null, so NULLs must collide (O6 upsert).
        b.HasIndex(x => new { x.ExternalRunId, x.Job }).IsUnique().AreNullsDistinct(false);
        b.HasIndex(x => x.Status);
    }
}

internal sealed class DeploymentVerificationConfiguration : IEntityTypeConfiguration<DeploymentVerification>
{
    public void Configure(EntityTypeBuilder<DeploymentVerification> b)
    {
        b.ToTable("DeploymentVerifications");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Baseline).Jsonb();
        b.Property(x => x.Post).Jsonb();
        b.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<DeploymentVerification, VerificationResultKind>("DeploymentVerifications", nameof(DeploymentVerification.Result));
        b.Property(x => x.Reason).HasMaxLength(FieldLimits.VerdictReason).IsRequired();
        b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.Cascade);
        // PL-16: a verdict is stored once and never flips. Pending rows (if anyone stores them) are not constrained.
        b.HasIndex(x => x.DeploymentId).IsUnique().HasFilter("\"Result\" <> 'Pending'").HasDatabaseName("IX_DeploymentVerifications_DeploymentId_Verdict");
    }
}

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> b)
    {
        b.ToTable("Jobs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Kind).HasMaxLength(FieldLimits.JobKind).IsRequired();
        b.Property(x => x.Payload).HasColumnType("jsonb");
        b.Property(x => x.NotBefore).HasDefaultValueSql("now()");
        b.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        b.Property(x => x.LeaseOwner).HasMaxLength(200);
        b.Property(x => x.TraceParent).HasMaxLength(100);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Job, JobStatus>("Jobs", nameof(Job.Status));
        b.HasIndex(x => new { x.Status, x.NotBefore });
        // One active job per incident (PL-10): the scheduler relies on this partial unique index.
        b.HasIndex(x => x.IncidentId)
            .IsUnique()
            .HasFilter("\"Status\" IN ('Queued', 'Running')")
            .HasDatabaseName("UX_Jobs_ActivePerIncident");
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> b)
    {
        b.ToTable("WebhookDeliveries");
        b.HasKey(x => x.DeliveryId);
        b.Property(x => x.DeliveryId).HasMaxLength(FieldLimits.DeliveryId);
        b.Property(x => x.Event).HasMaxLength(FieldLimits.DeliveryEvent).IsRequired();
        b.Property(x => x.RawBody).Jsonb();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<WebhookDelivery, WebhookDeliveryStatus>("WebhookDeliveries", nameof(WebhookDelivery.Status));
    }
}

internal sealed class IdempotencyKeyConfiguration : IEntityTypeConfiguration<IdempotencyKey>
{
    public void Configure(EntityTypeBuilder<IdempotencyKey> b)
    {
        b.ToTable("IdempotencyKeys");
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(200);
        b.Property(x => x.Operation).HasMaxLength(100).IsRequired();
        b.Property(x => x.Result).Jsonb();
    }
}

internal sealed class SavedSettingConfiguration : IEntityTypeConfiguration<SavedSetting>
{
    public void Configure(EntityTypeBuilder<SavedSetting> b)
    {
        b.ToTable("Settings");
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(100);
        b.Property(x => x.Value).HasMaxLength(SettingsCatalog.MaxValueLength).IsRequired();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class HostReportConfiguration : IEntityTypeConfiguration<HostReport>
{
    public void Configure(EntityTypeBuilder<HostReport> b)
    {
        b.ToTable("HostReports");
        b.HasKey(x => x.Host);
        b.Property(x => x.Host).HasMaxLength(20);
        b.Property(x => x.Report).Jsonb();
    }
}
