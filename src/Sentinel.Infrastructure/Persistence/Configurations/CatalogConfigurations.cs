using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("Users");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Email).HasMaxLength(320).IsRequired();
        b.HasIndex(x => x.Email).IsUnique();
        b.Property(x => x.PasswordHash).IsRequired();
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<User, UserRole>("Users", nameof(User.Role));
    }
}

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("Projects");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.HasMany(x => x.Services).WithOne().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Repositories).WithOne().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ServiceConfiguration : IEntityTypeConfiguration<Service>
{
    public void Configure(EntityTypeBuilder<Service> b)
    {
        b.ToTable("Services");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Language).HasMaxLength(50).IsRequired();
        b.HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();
        b.HasOne<Repository>().WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.SetNull);
        b.OwnsOne(x => x.Delivery, d =>
        {
            d.Property(x => x.CodePath).HasMaxLength(200);
            d.Property(x => x.PatchFolders).HasColumnType("text[]").HasDefaultValueSql("'{}'");
            d.Property(x => x.SandboxImage).HasMaxLength(200);
            d.Property(x => x.DatabaseConnectionName).HasMaxLength(60);
            d.Property(x => x.CiWorkflow).HasMaxLength(100);
            d.Property(x => x.CdWorkflow).HasMaxLength(100);
            d.Property(x => x.RollbackWorkflow).HasMaxLength(100);
        });
        b.Navigation(x => x.Delivery).IsRequired();
        b.HasMany(x => x.Environments).WithOne().HasForeignKey(e => e.ServiceId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.DetectionRules).WithOne().HasForeignKey(r => r.ServiceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ServiceEnvironmentConfiguration : IEntityTypeConfiguration<ServiceEnvironment>
{
    public void Configure(EntityTypeBuilder<ServiceEnvironment> b)
    {
        b.ToTable("Environments", t => t.HasCheckConstraint("CK_Environments_Name", "\"Name\" IN ('staging', 'production')"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Name).HasMaxLength(20).IsRequired();
        b.Property(x => x.BaseUrl).HasMaxLength(500).IsRequired();
        b.HasIndex(x => new { x.ServiceId, x.Name }).IsUnique();
    }
}

internal sealed class RepositoryConfiguration : IEntityTypeConfiguration<Repository>
{
    public void Configure(EntityTypeBuilder<Repository> b)
    {
        b.ToTable("Repositories");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        b.Property(x => x.Owner).HasMaxLength(100).IsRequired();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.DefaultBranch).HasMaxLength(100).IsRequired();
        b.HasIndex(x => new { x.Owner, x.Name });
    }
}

internal sealed class DetectionRuleConfiguration : IEntityTypeConfiguration<DetectionRule>
{
    public void Configure(EntityTypeBuilder<DetectionRule> b)
    {
        b.ToTable("DetectionRules");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UuidKey();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.EnumAsText<DetectionRule, DetectionRuleKind>("DetectionRules", nameof(DetectionRule.Kind));
    }
}
