using Sentinel.Domain;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Sentinel.Api.Auth;
using Sentinel.Api.Http;
using Sentinel.Api.Hubs;
using Sentinel.Infrastructure.Deployments;

namespace Sentinel.Api.Controllers;

/// <summary>
/// Deployments reported by cd.yml and rollback.yml, and the gate verdict sentinel-gate.sh polls (PL-16, FR-04, FR-16,
/// SRS 10.4 and 11.3). The pipeline authenticates with SENTINEL_PIPELINE_TOKEN; people use their JWT.
/// </summary>
[ApiController]
[Route("api/v1")]
public sealed class DeploymentsController(DeploymentService deployments) : ControllerBase
{
    /// <summary>The pipeline token or a signed-in user. Declaring the schemes also opts out of ApproverWritesConvention.</summary>
    public const string Schemes = PipelineTokenHandler.SchemeName + "," + JwtBearerDefaults.AuthenticationScheme;

    /// <summary>
    /// POST /deployments: 201 with {id, verificationUrl}. A repeat for the same (pipelineRunId, environment) returns
    /// 200 with the same body and records nothing, so a re-run job cannot create a second deployment.
    /// </summary>
    [HttpPost("deployments")]
    [Authorize(AuthenticationSchemes = Schemes, Roles = Roles.Pipeline + "," + Roles.Approver)]
    [ProducesResponseType<DeploymentCreatedDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<DeploymentCreatedDto>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Record(DeploymentReport report, [FromServices] IValidator<DeploymentReport> validator,
        [FromServices] IHubContext<IncidentHub> hub, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, report, ct) is { } invalid)
        {
            return invalid;
        }

        var actor = User.IsInRole(Roles.Pipeline) ? DeploymentService.PipelineActor : User.Identity?.Name ?? "unknown";
        var recorded = await deployments.RecordAsync(report, actor, ct);
        var d = recorded.Deployment;
        var body = new DeploymentCreatedDto(d.Id, $"/api/v1/deployments/{d.Id}/verification");
        if (!recorded.Created)
        {
            return Ok(body);
        }

        // Not persisted (IncidentEvents needs an incident): only tells the Deployments screen to refresh.
        await hub.Clients.Group(IncidentHub.OverviewGroup).SendAsync(
            "DeploymentRecorded", new { deploymentId = d.Id, serviceId = d.ServiceId, environment = d.Environment, version = d.Version, type = d.Type }, ct);
        return Created(body.VerificationUrl.Replace("/verification", string.Empty, StringComparison.Ordinal), body);
    }

    /// <summary>
    /// GET /deployments/{id}/verification: Pending until the post-deploy window has elapsed, then Passed, Failed or
    /// Inconclusive. A verdict is stored once and never flips.
    /// </summary>
    [HttpGet("deployments/{id:guid}/verification")]
    [Authorize(AuthenticationSchemes = Schemes)]
    [ProducesResponseType<VerificationDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<VerificationDto> Verification(Guid id, CancellationToken ct) => await deployments.GetVerificationAsync(id, ct);

    [HttpGet("deployments/{id:guid}")]
    [ProducesResponseType<DeploymentDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<DeploymentDto> Get(Guid id, CancellationToken ct) => await deployments.GetAsync(id, ct);

    [HttpGet("services/{id:guid}/deployments")]
    [ProducesResponseType<IReadOnlyList<DeploymentDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> List(Guid id, [FromQuery] string? environment, CancellationToken ct)
    {
        if (environment is not null && !EnvironmentNames.IsKnown(environment))
        {
            ModelState.AddModelError(nameof(environment), "environment " + EnvironmentNames.Rule);
            return ValidationProblem(ModelState);
        }

        return Ok(await deployments.ListAsync(id, environment, ct));
    }
}

/// <summary>SRS 10.4 rules for a deployment report.</summary>
public sealed class DeploymentReportValidator : AbstractValidator<DeploymentReport>
{
    public DeploymentReportValidator()
    {
        RuleFor(x => x.ServiceId).NotEmpty().MaximumLength(FieldLimits.ServiceName)
            .Matches("^([a-z0-9][a-z0-9-]*|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})$")
            .WithMessage("serviceId must be the service name (e.g. payments-api) or its uuid.");
        RuleFor(x => x.Environment).NotEmpty().Must(EnvironmentNames.IsKnown).WithMessage("environment " + EnvironmentNames.Rule);
        RuleFor(x => x.Version).NotEmpty().MaximumLength(FieldLimits.Version);
        RuleFor(x => x.CommitSha).NotEmpty().Matches("^[0-9a-fA-F]{7,40}$").WithMessage("commitSha must be 7 to 40 hex characters.");
        RuleFor(x => x.ImageTag).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(FieldLimits.ImageTag)
            .Must((report, tag) => report.Version is null || tag!.Contains(report.Version, StringComparison.Ordinal))
            .WithMessage("imageTag must contain the version (immutable version-sha tags, SRS A.4).");
        RuleFor(x => x.Type).NotNull().IsInEnum().WithMessage("type must be Normal, Fix or Rollback.");
        RuleFor(x => x.PipelineRunId).GreaterThan(0).When(x => x.PipelineRunId is not null);
    }
}
