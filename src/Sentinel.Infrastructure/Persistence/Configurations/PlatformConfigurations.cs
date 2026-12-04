using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence.Entities;

namespace Sentinel.Infrastructure.Persistence.Configurations;

internal sealed class TelemetryLogConfiguration : IEntityTypeConfiguration<TelemetryLog>
{
    public void Configure(EntityTypeBuilder<TelemetryLog> b)
    {
        b.ToTable("TelemetryLogs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseSerialColumn();
        b.Property(x => x.ServiceName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Environment).HasMaxLength(50).IsRequired();
        b.Property(x => x.Severity).HasMaxLength(20).IsRequired();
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
        b.Property(x => x.ServiceName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Name).HasMaxLength(300).IsRequired();
        b.Property(x => x.Status).HasMaxLength(10).IsRequired();
        b.Property(x => x.Attributes).Jsonb();
        b.HasIndex(x => x.TraceId);
        b.HasIndex(x => new { x.ServiceName, x.StartTime }).IsDescending(false, true);
        b.HasIndex(x => new { x.ServiceName, x.DurationMs }).IsDescending(false, true);
    }
}

internal sealed class DeploymentConfiguration : IEntityTypeConfiguration<Deployment>
{
    public void Configure(EntityTypeBuilder<Deployment> b)
    {
        b.ToTable("Deployments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Version).HasMaxLength(50).IsRequired();
        b.Property(x => x.CommitSha).HasMaxLength(40).IsRequired();
        b.Property(x => x.ImageTag).HasMaxLength(300).IsRequired();
        b.Property(x => x.TriggeredBy).HasMaxLength(200).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Deployment, DeploymentType>("Deployments", nameof(Deployment.Type));
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Deployment, DeploymentStatus>("Deployments", nameof(Deployment.Status));
        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceEnvironment>().WithMany().HasForeignKey(x => x.EnvironmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ServiceId, x.EnvironmentId, x.StartedAt }).IsDescending(false, false, true);
    }
}

internal sealed class PipelineRunConfiguration : IEntityTypeConfiguration<PipelineRun>
{
    public void Configure(EntityTypeBuilder<PipelineRun> b)
    {
        b.ToTable("PipelineRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.DeliveryId).HasMaxLength(100).IsRequired();
        b.HasIndex(x => x.DeliveryId).IsUnique();
        b.Property(x => x.Workflow).HasMaxLength(100).IsRequired();
        b.Property(x => x.Job).HasMaxLength(100);
        b.Property(x => x.Url).HasMaxLength(500).IsRequired();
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
        b.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> b)
    {
        b.ToTable("Jobs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Kind).HasMaxLength(100).IsRequired();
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
        b.Property(x => x.DeliveryId).HasMaxLength(100);
        b.Property(x => x.Event).HasMaxLength(50).IsRequired();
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
