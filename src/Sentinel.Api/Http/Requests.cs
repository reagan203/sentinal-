using FluentValidation;
using Sentinel.Domain;

namespace Sentinel.Api.Http;

/// <summary>page >= 1, 1 <= pageSize <= 100.</summary>
public sealed class PageQuery
{
    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 20;
}

public sealed class PageQueryValidator : AbstractValidator<PageQuery>
{
    public PageQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed record CreateProjectRequest(string Name);

public sealed class CreateProjectRequestValidator : AbstractValidator<CreateProjectRequest>
{
    public CreateProjectRequestValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
}

public sealed record EnvironmentInput(string Name, string BaseUrl, bool RequiresApproval);

public sealed record CreateServiceRequest(string Name, string Language, IReadOnlyList<EnvironmentInput>? Environments);

public sealed class CreateServiceRequestValidator : AbstractValidator<CreateServiceRequest>
{
    public CreateServiceRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Language).NotEmpty().MaximumLength(50);
        RuleForEach(x => x.Environments).ChildRules(env =>
        {
            env.RuleFor(e => e.Name).Must(n => n is "staging" or "production").WithMessage("Environment name must be staging or production.");
            env.RuleFor(e => e.BaseUrl).Must(u => Uri.TryCreate(u, UriKind.Absolute, out _)).WithMessage("BaseUrl must be an absolute URL.");
        });
        RuleFor(x => x.Environments).Must(e => e is null || e.Select(x => x.Name).Distinct().Count() == e.Count)
            .WithMessage("Environment names must be unique.");
    }
}

public sealed record ConnectRepositoryRequest(string Owner, string Name, string? DefaultBranch, long? InstallationId);

public sealed class ConnectRepositoryRequestValidator : AbstractValidator<ConnectRepositoryRequest>
{
    public ConnectRepositoryRequestValidator()
    {
        RuleFor(x => x.Owner).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.DefaultBranch).MaximumLength(100);
    }
}

public sealed record UpdateDetectionRuleRequest(double? Threshold, int? MinRequests, int? Windows, bool? Enabled);

public sealed class UpdateDetectionRuleRequestValidator : AbstractValidator<UpdateDetectionRuleRequest>
{
    public UpdateDetectionRuleRequestValidator()
    {
        RuleFor(x => x.Threshold).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinRequests).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Windows).InclusiveBetween(1, 10);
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

    public int PageSize { get; set; } = 20;
}

public sealed class IncidentListQueryValidator : AbstractValidator<IncidentListQuery>
{
    public IncidentListQueryValidator()
    {
        RuleForEach(x => x.Status).IsInEnum();
        RuleFor(x => x.Q).MaximumLength(200);
        RuleFor(x => x.Severity).IsInEnum();
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
