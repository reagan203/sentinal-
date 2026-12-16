using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Api.Http;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Api.Controllers;

/// <summary>Service details, health, metric series and detection rules.</summary>
[ApiController]
[Route("api/v1/services")]
public sealed class ServicesController(CatalogQueries catalog, ServiceTelemetryQueries telemetry) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType<ServiceDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<ServiceDto> Get(Guid id, CancellationToken ct) => await catalog.GetServiceAsync(id, ct);

    /// <summary>Changes the language, repository, environments or delivery settings. The name is fixed: telemetry is matched on it.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<ServiceDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Update(Guid id, UpdateServiceRequest request, [FromServices] IValidator<UpdateServiceRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var environments = (request.Environments ?? []).Select(e => (e.Name, e.BaseUrl, e.RequiresApproval)).ToList();
        return Ok(await catalog.UpdateServiceAsync(id, request.Language, request.RepositoryId, environments, request.Delivery?.ToEntity(), ct));
    }

    [HttpGet("{id:guid}/health")]
    [ProducesResponseType<ServiceHealthDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Health(Guid id, [FromQuery] string environment = "production", CancellationToken ct = default)
    {
        if (environment is not ("staging" or "production"))
        {
            ModelState.AddModelError(nameof(environment), "environment must be staging or production.");
            return ValidationProblem(ModelState);
        }

        return Ok(await telemetry.HealthAsync(id, environment, ct));
    }

    [HttpGet("{id:guid}/metrics")]
    [ProducesResponseType<MetricSeriesDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Metrics(Guid id, [FromQuery] string? name, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct)
    {
        if (name is null || !MetricNames.All.Contains(name))
        {
            ModelState.AddModelError(nameof(name), $"name must be one of: {string.Join(", ", MetricNames.All)}.");
        }

        if (from is not null && to is not null && from >= to)
        {
            ModelState.AddModelError(nameof(from), "from must be before to.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return Ok(await telemetry.SeriesAsync(id, name!, from, to, ct));
    }

    [HttpGet("{id:guid}/detection-rules")]
    [ProducesResponseType<IReadOnlyList<DetectionRuleDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<DetectionRuleDto>> Rules(Guid id, CancellationToken ct) => await catalog.ListRulesAsync(id, ct);

    [HttpPut("{id:guid}/detection-rules/{ruleId:guid}")]
    [ProducesResponseType<DetectionRuleDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    public async Task<IActionResult> UpdateRule(Guid id, Guid ruleId, UpdateDetectionRuleRequest request,
        [FromServices] IValidator<UpdateDetectionRuleRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await catalog.UpdateRuleAsync(id, ruleId, request.Threshold, request.MinRequests, request.Windows, request.Enabled, ct));
    }
}

/// <summary>GET /environments: every service environment with its current version (PL-16 adds verdicts).</summary>
[ApiController]
[Route("api/v1/environments")]
public sealed class EnvironmentsController(CatalogQueries catalog, ServiceTelemetryQueries telemetry) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<EnvironmentStatusDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    public async Task<IReadOnlyList<EnvironmentStatusDto>> List(CancellationToken ct)
    {
        var rows = await catalog.ListEnvironmentsAsync(ct);
        var result = new List<EnvironmentStatusDto>(rows.Count);
        foreach (var (status, _) in rows)
        {
            var health = await telemetry.HealthAsync(status.ServiceId, status.Name, ct);
            result.Add(status with { Health = health.Status });
        }

        return result;
    }
}
