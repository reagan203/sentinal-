using System.Text.RegularExpressions;
using FluentValidation;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.Api.Http;

/// <summary>Page sizes of every list endpoint (CLAUDE.md: at most 100).</summary>
internal static class Paging
{
    public const int DefaultSize = 20;
    public const int MaxSize = 100;
}

/// <summary>page >= 1, 1 <= pageSize <= 100.</summary>
public sealed class PageQuery
{
    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = Paging.DefaultSize;
}

public sealed class PageQueryValidator : AbstractValidator<PageQuery>
{
    public PageQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, Paging.MaxSize);
    }
}

public sealed record CreateProjectRequest(string Name);

public sealed class CreateProjectRequestValidator : AbstractValidator<CreateProjectRequest>
{
    public CreateProjectRequestValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(FieldLimits.Name);
}

public sealed record EnvironmentInput(string Name, string BaseUrl, bool RequiresApproval);

public sealed record CreateServiceRequest(string Name, string Language, IReadOnlyList<EnvironmentInput>? Environments, Guid? RepositoryId, ServiceDeliveryInput? Delivery);

/// <summary>Everything is optional; a field that is left out keeps its value.</summary>
public sealed record UpdateServiceRequest(string? Language, IReadOnlyList<EnvironmentInput>? Environments, Guid? RepositoryId, ServiceDeliveryInput? Delivery);

/// <summary>
/// How Sentinel fixes and ships the service (PL-24). Sent as a whole: a field that is left out or empty is cleared, and
/// Sentinel then only diagnoses the service until the rest is filled in again.
/// </summary>
public sealed record ServiceDeliveryInput(string? CodePath, IReadOnlyList<string>? PatchFolders, string? SandboxImage, string? DatabaseConnectionName,
    string? CiWorkflow, string? CdWorkflow, string? RollbackWorkflow)
{
    public ServiceDelivery ToEntity() => new()
    {
        CodePath = Clean(CodePath), PatchFolders = [.. (PatchFolders ?? []).Select(f => f.Trim())], SandboxImage = Clean(SandboxImage),
        DatabaseConnectionName = Clean(DatabaseConnectionName), CiWorkflow = Clean(CiWorkflow), CdWorkflow = Clean(CdWorkflow), RollbackWorkflow = Clean(RollbackWorkflow),
    };

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed partial class ServiceDeliveryInputValidator : AbstractValidator<ServiceDeliveryInput>
{
    private const int MaxPatchFolders = 10;

    public ServiceDeliveryInputValidator()
    {
        const string folder = "must be a folder inside the repository, such as demo/PaymentsApi: no leading slash, no '..', no hidden folders.";
        When(x => ServiceDeliveryInput.Clean(x.CodePath) is not null, () => RuleFor(x => x.CodePath)
            .Must(p => p!.Trim() == CodeProject.Root || CodeProject.IsFolder(p.Trim())).WithMessage("codePath " + folder + " Use . for the repository root."));
        RuleFor(x => x.PatchFolders).Must(f => f is null || f.Count <= MaxPatchFolders).WithMessage($"At most {MaxPatchFolders} patch folders.");
        RuleForEach(x => x.PatchFolders).Must(f => CodeProject.IsFolder(f?.Trim())).WithMessage("A patch folder " + folder);
        When(x => ServiceDeliveryInput.Clean(x.SandboxImage) is not null, () => RuleFor(x => x.SandboxImage)
            .Must(i => SandboxOptions.IsSandboxImage(i!.Trim())).WithMessage($"sandboxImage must be a local image named {SandboxOptions.ImagePrefix}*, built with scripts/build-sandbox-image."));
        When(x => ServiceDeliveryInput.Clean(x.DatabaseConnectionName) is not null, () => RuleFor(x => x.DatabaseConnectionName)
            .Must(n => DockerSandboxRunner.IsConnectionName(n!.Trim())).WithMessage("databaseConnectionName must be a ConnectionStrings name: a letter, then letters, digits or _."));
        When(x => ServiceDeliveryInput.Clean(x.RollbackWorkflow) is not null, () => RuleFor(x => x.RollbackWorkflow)
            .Must(w => w!.Length <= FieldLimits.Workflow && WorkflowFilePattern().IsMatch(w.Trim())).WithMessage("rollbackWorkflow must be a workflow file name, such as rollback.yml."));
        RuleFor(x => x.CiWorkflow).MaximumLength(FieldLimits.Workflow);
        RuleFor(x => x.CdWorkflow).MaximumLength(FieldLimits.Workflow);
        RuleFor(x => x).Must(x => ServiceDeliveryInput.Clean(x.CiWorkflow) is not { } ci || !string.Equals(ci, ServiceDeliveryInput.Clean(x.CdWorkflow), StringComparison.OrdinalIgnoreCase))
            .WithName("cdWorkflow").WithMessage("The CI and the deployment workflow must be different workflows.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*\.ya?ml\z")]
    private static partial Regex WorkflowFilePattern();
}

public sealed class CreateServiceRequestValidator : AbstractValidator<CreateServiceRequest>
{
    public CreateServiceRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(FieldLimits.ServiceName);
        RuleFor(x => x.Language).NotEmpty().MaximumLength(FieldLimits.Language);
        RuleFor(x => x.Delivery!).SetValidator(new ServiceDeliveryInputValidator()).When(x => x.Delivery is not null);
        RuleForEach(x => x.Environments).SetValidator(new EnvironmentInputValidator());
        RuleFor(x => x.Environments).Must(EnvironmentInputValidator.UniqueNames).WithMessage(EnvironmentInputValidator.UniqueNamesMessage);
    }
}

public sealed class UpdateServiceRequestValidator : AbstractValidator<UpdateServiceRequest>
{
    public UpdateServiceRequestValidator()
    {
        RuleFor(x => x).Must(x => x.Language is not null || x.Environments is not null || x.RepositoryId is not null || x.Delivery is not null)
            .WithName("body").WithMessage("Nothing to change.");
        RuleFor(x => x.Language).NotEmpty().MaximumLength(FieldLimits.Language).When(x => x.Language is not null);
        RuleFor(x => x.Delivery!).SetValidator(new ServiceDeliveryInputValidator()).When(x => x.Delivery is not null);
        RuleForEach(x => x.Environments).SetValidator(new EnvironmentInputValidator());
        RuleFor(x => x.Environments).Must(EnvironmentInputValidator.UniqueNames).WithMessage(EnvironmentInputValidator.UniqueNamesMessage);
    }
}

public sealed class EnvironmentInputValidator : AbstractValidator<EnvironmentInput>
{
    public const string UniqueNamesMessage = "Environment names must be unique.";

    public EnvironmentInputValidator()
    {
        RuleFor(e => e.Name).Must(EnvironmentNames.IsKnown).WithMessage("Environment name " + EnvironmentNames.Rule);
        RuleFor(e => e.BaseUrl).MaximumLength(FieldLimits.Url)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var url) && url.Scheme is "http" or "https").WithMessage("BaseUrl must be an absolute http or https URL.");
    }

    public static bool UniqueNames(IReadOnlyList<EnvironmentInput>? environments) =>
        environments is null || environments.Select(x => x.Name).Distinct().Count() == environments.Count;
}

public sealed record ConnectRepositoryRequest(string Owner, string Name, string? DefaultBranch, long? InstallationId);

public sealed class ConnectRepositoryRequestValidator : AbstractValidator<ConnectRepositoryRequest>
{
    public ConnectRepositoryRequestValidator()
    {
        RuleFor(x => x.Owner).NotEmpty().MaximumLength(FieldLimits.RepositoryPart);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(FieldLimits.RepositoryPart);
        RuleFor(x => x.DefaultBranch).MaximumLength(FieldLimits.RepositoryPart);
    }
}

public sealed record UpdateDetectionRuleRequest(double? Threshold, int? MinRequests, int? Windows, bool? Enabled);

public sealed class UpdateDetectionRuleRequestValidator : AbstractValidator<UpdateDetectionRuleRequest>
{
    /// <summary>A rule looks at one-minute windows; more than this would detect far too late.</summary>
    private const int MaxWindows = 10;

    public UpdateDetectionRuleRequestValidator()
    {
        RuleFor(x => x.Threshold).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinRequests).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Windows).InclusiveBetween(1, MaxWindows);
    }
}

public sealed class IncidentListQuery
{
    /// <summary>Repeatable: status=AwaitingApproval&status=AwaitingProductionApproval matches either.</summary>
    public IncidentState[] Status { get; set; } = [];

    public Sentinel.Domain.Severity? Severity { get; set; }

    public Guid? ServiceId { get; set; }

    /// <summary>Part of the title or the key, any case.</summary>
    public string? Q { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = Paging.DefaultSize;
}

public sealed class IncidentListQueryValidator : AbstractValidator<IncidentListQuery>
{
    private const int MaxSearchLength = 200;

    public IncidentListQueryValidator()
    {
        RuleForEach(x => x.Status).IsInEnum();
        RuleFor(x => x.Q).MaximumLength(MaxSearchLength);
        RuleFor(x => x.Severity).IsInEnum();
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, Paging.MaxSize);
    }
}
