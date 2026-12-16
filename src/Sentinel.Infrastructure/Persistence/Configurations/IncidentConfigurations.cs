using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence.Configurations;

internal sealed class IncidentConfiguration : IEntityTypeConfiguration<Incident>
{
    public void Configure(EntityTypeBuilder<Incident> b)
    {
        b.ToTable("Incidents");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Key).HasMaxLength(30).IsRequired();
        b.HasIndex(x => x.Key).IsUnique();
        b.Property(x => x.Title).HasMaxLength(FieldLimits.IncidentTitle).IsRequired();
        b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Incident, Severity>("Incidents", nameof(Incident.Severity));
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(40);
        b.EnumAsText<Incident, IncidentState>("Incidents", nameof(Incident.State));
        b.Property(x => x.FailedDeliveryState).HasConversion<string>().HasMaxLength(40);
        b.Property(x => x.Fingerprint).HasMaxLength(FieldLimits.Fingerprint).IsRequired();
        b.HasIndex(x => x.Fingerprint);
        b.HasIndex(x => new { x.State, x.StartedAt });
        // PL-24: the unfiltered list (Overview, History) reads the newest page without sorting the table.
        b.HasIndex(x => x.StartedAt).IsDescending();

        // Optimistic concurrency token (PL-04, deep-end O2 fencing). An explicit column, not xmin: the event publisher's
        // LastSequence bump (O3) is not a state change and must not make the orchestrator's own copy look stale.
        // Every writer of incident state bumps it: EfIncidentStore.SaveAsync and IncidentCommands.CloseAsync.
        b.Property(x => x.RowVersion).HasColumnName("Version").HasColumnType("bigint").HasDefaultValue(0u).IsConcurrencyToken();
        // Deep-end O3: gap-free per-incident event sequence, bumped with UPDATE ... RETURNING.
        b.Property(x => x.LastSequence).HasDefaultValue(0).IsRequired();
        // Deep-end O5: workflow definition version.
        b.Property(x => x.WorkflowVersion).HasDefaultValue(1).IsRequired();

        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Evidence).WithOne().HasForeignKey(e => e.IncidentId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Findings).WithOne().HasForeignKey(f => f.IncidentId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Investigations).WithOne().HasForeignKey(i => i.IncidentId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Remediations).WithOne().HasForeignKey(r => r.IncidentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class IncidentEventConfiguration : IEntityTypeConfiguration<IncidentEvent>
{
    public void Configure(EntityTypeBuilder<IncidentEvent> b)
    {
        b.ToTable("IncidentEvents");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseSerialColumn();
        b.Property(x => x.Type).HasMaxLength(50).IsRequired();
        b.Property(x => x.Payload).Jsonb();
        b.HasIndex(x => new { x.IncidentId, x.Sequence }).IsUnique();
        b.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EvidenceConfiguration : IEntityTypeConfiguration<EvidenceItem>
{
    public void Configure(EntityTypeBuilder<EvidenceItem> b)
    {
        b.ToTable("Evidence");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.IncidentId);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<EvidenceItem, EvidenceType>("Evidence", nameof(EvidenceItem.Type));
        b.Property(x => x.Source).HasMaxLength(200).IsRequired();
        b.Property(x => x.ToolCallId).HasMaxLength(200).IsRequired();
        b.Property(x => x.Content).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.ObservedAt);
        b.HasIndex(x => new { x.IncidentId, x.ObservedAt });
    }
}

internal sealed class InvestigationConfiguration : IEntityTypeConfiguration<Investigation>
{
    public void Configure(EntityTypeBuilder<Investigation> b)
    {
        b.ToTable("Investigations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Investigation, InvestigationStatus>("Investigations", nameof(Investigation.Status));
        b.HasMany(x => x.AgentRuns).WithOne().HasForeignKey(r => r.InvestigationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AgentRunConfiguration : IEntityTypeConfiguration<AgentRun>
{
    public void Configure(EntityTypeBuilder<AgentRun> b)
    {
        b.ToTable("AgentRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Agent).HasMaxLength(100).IsRequired();
        b.Property(x => x.Model).HasMaxLength(FieldLimits.ModelName).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<AgentRun, AgentRunStatus>("AgentRuns", nameof(AgentRun.Status));
        b.Property(x => x.Input).Jsonb();
        b.Property(x => x.Output).Jsonb();
    }
}

internal sealed class FindingConfiguration : IEntityTypeConfiguration<Finding>
{
    public void Configure(EntityTypeBuilder<Finding> b)
    {
        b.ToTable("Findings", t => t.HasCheckConstraint("CK_Findings_Confidence", "\"Confidence\" >= 0 AND \"Confidence\" <= 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Finding, FindingKind>("Findings", nameof(Finding.Kind));
        b.Property(x => x.Description).IsRequired();
        b.Property(x => x.Confidence).HasColumnType("numeric(3,2)");
        b.Property(x => x.EvidenceIds).HasColumnType("uuid[]");
        b.HasOne<AgentRun>().WithMany().HasForeignKey(x => x.AgentRunId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class RemediationConfiguration : IEntityTypeConfiguration<Remediation>
{
    public const string MergeCommitShaColumn = "MergeCommitSha";

    /// <summary>PL-18: a Kind = Rollback remediation's environment (staging | production). Shadow property.</summary>
    public const string RollbackEnvironmentColumn = "RollbackEnvironment";

    /// <summary>PL-18: the verified deployment a rollback returns to. Shadow property.</summary>
    public const string RollbackTargetDeploymentIdColumn = "RollbackTargetDeploymentId";

    /// <summary>PL-18: when rollback.yml was dispatched for this rollback. Shadow property.</summary>
    public const string RollbackDispatchedAtColumn = "RollbackDispatchedAt";

    public void Configure(EntityTypeBuilder<Remediation> b)
    {
        b.ToTable("Remediations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Remediation, RemediationKind>("Remediations", nameof(Remediation.Kind));
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.EnumAsText<Remediation, RemediationStatus>("Remediations", nameof(Remediation.Status));
        b.Property(x => x.BranchName).HasMaxLength(200);
        b.Property(x => x.BaseSha).HasMaxLength(64);
        b.HasIndex(x => x.BranchName);
        // PL-15: merge commit of the fix PR, so payments-cd runs (head_sha = merge commit) link back. Shadow property:
        // no change to the shared Domain entity.
        b.Property<string?>(MergeCommitShaColumn).HasMaxLength(FieldLimits.CommitSha);
        b.HasIndex(MergeCommitShaColumn);
        // PL-18: rollbacks are remediations of Kind Rollback; their target lives in shadow columns.
        b.Property<string?>(RollbackEnvironmentColumn).HasMaxLength(FieldLimits.EnvironmentName);
        b.Property<Guid?>(RollbackTargetDeploymentIdColumn);
        b.HasOne<Deployment>().WithMany().HasForeignKey(RollbackTargetDeploymentIdColumn).OnDelete(DeleteBehavior.Restrict);
        b.Property<DateTimeOffset?>(RollbackDispatchedAtColumn);
        b.Property(x => x.Diff).HasColumnType("text").IsRequired();
        b.HasMany(x => x.ValidationRuns).WithOne().HasForeignKey(v => v.RemediationId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Approvals).WithOne().HasForeignKey(a => a.RemediationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ValidationRunConfiguration : IEntityTypeConfiguration<ValidationRun>
{
    public void Configure(EntityTypeBuilder<ValidationRun> b)
    {
        b.ToTable("ValidationRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<ValidationRun, ValidationOutcome>("ValidationRuns", nameof(ValidationRun.Outcome));
        b.Property(x => x.Report).Jsonb();
        b.Property(x => x.Logs).HasColumnType("text").IsRequired();
    }
}

internal sealed class ApprovalConfiguration : IEntityTypeConfiguration<Approval>
{
    public void Configure(EntityTypeBuilder<Approval> b)
    {
        b.ToTable("Approvals");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Decision).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<Approval, ApprovalDecision>("Approvals", nameof(Approval.Decision));
        b.Property(x => x.Reason).HasMaxLength(FieldLimits.DecisionText);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        // PL-18 (PL-T40): exactly one decision per remediation, even when two approvers race.
        b.HasIndex(x => x.RemediationId).IsUnique();
    }
}
