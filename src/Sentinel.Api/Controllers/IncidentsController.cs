using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Api.Controllers;

/// <summary>Incident read side (FR-06, SRS 10.1). {id} is the uuid or the key (INC-1042).</summary>
[ApiController]
[Route("api/v1/incidents")]
public sealed class IncidentsController(IncidentQueries incidents) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<Paged<IncidentSummaryDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    public async Task<IActionResult> List([FromQuery] IncidentListQuery query, [FromServices] IValidator<IncidentListQuery> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, query, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await incidents.ListAsync(query.Status, query.Severity, query.Page, query.PageSize, ct));
    }

    [HttpGet("{id}")]
    [ProducesResponseType<IncidentDetailDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IncidentDetailDto> Get(string id, CancellationToken ct) => await incidents.GetAsync(id, ct);

    /// <summary>Persisted events ordered by sequence; afterSequence fills a reconnect gap (deep-end R1).</summary>
    [HttpGet("{id}/timeline")]
    [ProducesResponseType<IReadOnlyList<IncidentEventDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Timeline(string id, [FromQuery] long afterSequence = 0, CancellationToken ct = default)
    {
        if (afterSequence < 0)
        {
            ModelState.AddModelError(nameof(afterSequence), "afterSequence must be 0 or greater.");
            return ValidationProblem(ModelState);
        }

        return Ok(await incidents.TimelineAsync(id, afterSequence, ct));
    }

    [HttpGet("{id}/evidence")]
    [ProducesResponseType<IReadOnlyList<EvidenceDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<EvidenceDto>> Evidence(string id, CancellationToken ct) => await incidents.EvidenceAsync(id, ct);

    [HttpGet("{id}/findings")]
    [ProducesResponseType<IReadOnlyList<FindingDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<FindingDto>> Findings(string id, CancellationToken ct) => await incidents.FindingsAsync(id, ct);

    [HttpGet("{id}/agents")]
    [ProducesResponseType<IReadOnlyList<AgentRunDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<AgentRunDto>> Agents(string id, CancellationToken ct) => await incidents.AgentRunsAsync(id, ct);

    [HttpGet("{id}/remediations")]
    [ProducesResponseType<IReadOnlyList<RemediationDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<RemediationDto>> Remediations(string id, CancellationToken ct) => await incidents.RemediationsAsync(id, ct);

    [HttpGet("{id}/report")]
    [Produces("text/markdown")]
    [ProducesResponseType<string>(StatusCodes.Status200OK, "text/markdown")]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Report(string id, CancellationToken ct) =>
        Content(await incidents.ReportAsync(id, ct), "text/markdown; charset=utf-8");
}

/// <summary>Remediation read side; approve/reject/pipeline arrive in PL-18.</summary>
[ApiController]
[Route("api/v1/remediations")]
public sealed class RemediationsController(IncidentQueries incidents) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType<RemediationDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<RemediationDto> Get(Guid id, CancellationToken ct) => await incidents.RemediationAsync(id, ct);

    [HttpGet("{id:guid}/diff")]
    [Produces("text/x-diff")]
    [ProducesResponseType<string>(StatusCodes.Status200OK, "text/x-diff")]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Diff(Guid id, CancellationToken ct) => Content(await incidents.DiffAsync(id, ct), "text/x-diff; charset=utf-8");

    [HttpGet("{id:guid}/validation")]
    [ProducesResponseType<IReadOnlyList<ValidationRunDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<IReadOnlyList<ValidationRunDto>> Validation(Guid id, CancellationToken ct) => await incidents.ValidationAsync(id, ct);
}
