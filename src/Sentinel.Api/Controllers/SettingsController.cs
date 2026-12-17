using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Api.Auth;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Settings;

namespace Sentinel.Api.Controllers;

/// <summary>
/// The Settings page (PL-25). Approver only, reads included: they show how Sentinel is wired. Secrets are reported as set
/// or missing, never as a value. Changes apply when the API and the worker restart.
/// </summary>
[ApiController]
[Route("api/v1/settings")]
[Authorize(Policy = Policies.Approver)]
public sealed class SettingsController(SettingsService settings) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<SettingsDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    public async Task<SettingsDto> Get(CancellationToken ct) => await settings.GetAsync(ct);

    /// <summary>Saves all changes or none. A 400 names each setting that was refused and why.</summary>
    [HttpPatch]
    [ProducesResponseType<SettingsDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Update(UpdateSettingsRequest request, [FromServices] IValidator<UpdateSettingsRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        foreach (var (key, problem) in await settings.UpdateAsync(request.Changes, CurrentUser.Id(User), ct))
        {
            ModelState.AddModelError(key, problem);
        }

        return ModelState.IsValid ? Ok(await settings.GetAsync(ct)) : ValidationProblem(ModelState);
    }
}

public sealed record UpdateSettingsRequest(IReadOnlyList<SettingChange> Changes);

public sealed class UpdateSettingsRequestValidator : AbstractValidator<UpdateSettingsRequest>
{
    private const int MaxChanges = 50;

    public UpdateSettingsRequestValidator()
    {
        RuleFor(x => x.Changes).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Nothing to change.")
            .Must(c => c.Count <= MaxChanges).WithMessage($"At most {MaxChanges} changes at once.")
            .Must(c => c.All(x => !string.IsNullOrEmpty(x?.Key))).WithMessage("Each change needs a key.")
            .Must(c => c.DistinctBy(x => x.Key).Count() == c.Count).WithMessage("Each setting can be changed once.");
    }
}
