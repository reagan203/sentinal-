using Sentinel.Domain;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Api.Controllers;

/// <summary>
/// Human decisions on a fix (PL-18, FR-13, SRS 6). Approver only (ApproverWritesConvention). Every guard is checked on
/// the server; a wrong state answers 409 problem+json with type invalid-state and currentState.
/// </summary>
[ApiController]
[Route("api/v1/remediations")]
public sealed class RemediationDecisionsController(ApprovalCommands approvals) : ControllerBase
{
    private const int MaxIdempotencyKeyLength = 100;

    /// <summary>
    /// Approve. 409 unless the incident is AwaitingApproval, this is the latest attempt and its latest validation
    /// Passed, and no decision exists yet. An Idempotency-Key header replays the first answer for 10 minutes.
    /// </summary>
    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType<ApprovalDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Approve(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ApproveRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromServices] IValidator<ApproveRequest> validator, CancellationToken ct)
    {
        if (request is not null && await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await approvals.ApproveAsync(id, CurrentUserId(), request?.Comment, idempotencyKey is { Length: <= MaxIdempotencyKeyLength } k ? k : null, ct));
    }

    /// <summary>Reject with a reason of at least 10 characters (PL-T39); same state guard as approve.</summary>
    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType<ApprovalDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Reject(Guid id, RejectRequest request, [FromServices] IValidator<RejectRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await approvals.RejectAsync(id, CurrentUserId(), request.Reason!, ct));
    }

    /// <summary>The fix PR and its workflow runs, oldest first.</summary>
    [HttpGet("{id:guid}/pipeline")]
    [ProducesResponseType<RemediationPipelineDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<RemediationPipelineDto> Pipeline(Guid id, CancellationToken ct) => await approvals.PipelineAsync(id, ct);

    private Guid CurrentUserId() => CurrentUser.Id(User);
}

/// <summary>Rollbacks (PL-18, FR-19): propose against a verified target, approve once, dispatch once.</summary>
[ApiController]
[Route("api/v1")]
public sealed class RollbacksController(ApprovalCommands approvals) : ControllerBase
{
    /// <summary>Propose (does not dispatch). 409 when no verified version other than the current one exists.</summary>
    [HttpPost("services/{id:guid}/rollback")]
    [ProducesResponseType<RollbackDto>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Propose(Guid id, RollbackRequest request, [FromServices] IValidator<RollbackRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var rollback = await approvals.ProposeRollbackAsync(id, request, ct);
        return Created($"/api/v1/rollbacks/{rollback.Id}", rollback);
    }

    /// <summary>Approve a proposed rollback: 202; the worker dispatches rollback.yml with idempotency key rollback:{id}.</summary>
    [HttpPost("rollbacks/{id:guid}/approve")]
    [ProducesResponseType<RollbackDto>(StatusCodes.Status202Accepted)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct) =>
        Accepted(await approvals.ApproveRollbackAsync(id, CurrentUser.Id(User), ct));

    /// <summary>Turn a proposed rollback down with a reason of at least 10 characters. Nothing is dispatched.</summary>
    [HttpPost("rollbacks/{id:guid}/reject")]
    [ProducesResponseType<RollbackDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Reject(Guid id, RejectRequest request, [FromServices] IValidator<RejectRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await approvals.RejectRollbackAsync(id, CurrentUser.Id(User), request.Reason!, ct));
    }
}

internal static class CurrentUser
{
    /// <summary>The JWT "sub" (users only reach these routes: Approver policy on the JWT scheme).</summary>
    public static Guid Id(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub"), out var id) ? id : throw new InvalidOperationException("The token has no user id.");
}

public sealed class CreateIncidentRequestValidator : AbstractValidator<CreateIncidentRequest>
{
    public CreateIncidentRequestValidator()
    {
        RuleFor(x => x.ServiceId).NotNull().NotEqual(Guid.Empty);
        RuleFor(x => x.Title).Cascade(CascadeMode.Stop).NotEmpty().Must(t => t!.Trim().Length is >= 1 and <= FieldLimits.IncidentTitle).WithMessage($"title must be 1 to {FieldLimits.IncidentTitle} characters.");
        RuleFor(x => x.Severity).NotNull().IsInEnum();
        RuleFor(x => x.Fingerprint).MaximumLength(FieldLimits.Fingerprint);
    }
}

public sealed class ApproveRequestValidator : AbstractValidator<ApproveRequest>
{
    public ApproveRequestValidator() => RuleFor(x => x.Comment).MaximumLength(FieldLimits.DecisionText);
}

public sealed class CloseIncidentRequestValidator : AbstractValidator<CloseIncidentRequest>
{
    public CloseIncidentRequestValidator() => RuleFor(x => x.Reason).MaximumLength(FieldLimits.EventText);
}

public sealed class RejectRequestValidator : AbstractValidator<RejectRequest>
{
    public RejectRequestValidator()
    {
        RuleFor(x => x.Reason).Cascade(CascadeMode.Stop).NotEmpty()
            .Must(r => r!.Trim().Length >= ApprovalCommands.MinRejectReasonLength)
            .WithMessage($"reason must be at least {ApprovalCommands.MinRejectReasonLength} characters (trimmed).")
            .MaximumLength(FieldLimits.DecisionText);
    }
}

public sealed class RollbackRequestValidator : AbstractValidator<RollbackRequest>
{
    public RollbackRequestValidator()
    {
        RuleFor(x => x.Environment).NotEmpty().Must(EnvironmentNames.IsKnown).WithMessage("environment " + EnvironmentNames.Rule);
        RuleFor(x => x.Reason).NotEmpty().Must(r => !string.IsNullOrWhiteSpace(r)).MaximumLength(FieldLimits.DecisionText);
        RuleFor(x => x.TargetVersion).MaximumLength(FieldLimits.Version);
    }
}
