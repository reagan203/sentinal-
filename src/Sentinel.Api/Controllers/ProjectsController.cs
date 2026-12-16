using Sentinel.Infrastructure.GitHub;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Api.Controllers;

/// <summary>Projects, service registration and repository connection (FR-01, FR-02 route).</summary>
[ApiController]
[Route("api/v1/projects")]
public sealed class ProjectsController(CatalogQueries catalog) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ProjectDto>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    public async Task<IActionResult> Create(CreateProjectRequest request, [FromServices] IValidator<CreateProjectRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var project = await catalog.CreateProjectAsync(request.Name, ct);
        return CreatedAtAction(nameof(Get), new { id = project.Id }, project);
    }

    [HttpGet]
    [ProducesResponseType<Paged<ProjectDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    public async Task<IActionResult> List([FromQuery] PageQuery query, [FromServices] IValidator<PageQuery> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, query, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await catalog.ListProjectsAsync(query.Page, query.PageSize, ct));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ProjectDetailDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<ProjectDetailDto> Get(Guid id, CancellationToken ct) => await catalog.GetProjectAsync(id, ct);

    [HttpPost("{id:guid}/services")]
    [ProducesResponseType<ServiceDto>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> CreateService(Guid id, CreateServiceRequest request, [FromServices] IValidator<CreateServiceRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var environments = (request.Environments ?? []).Select(e => (e.Name, e.BaseUrl, e.RequiresApproval)).ToList();
        var service = await catalog.CreateServiceAsync(id, request.Name, request.Language, request.RepositoryId, environments, request.Delivery?.ToEntity(), ct);
        return CreatedAtAction(nameof(ServicesController.Get), "Services", new { id = service.Id }, service);
    }

    [HttpPost("{id:guid}/repositories")]
    [ProducesResponseType<RepositoryDto>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> ConnectRepository(Guid id, ConnectRepositoryRequest request, [FromServices] IValidator<ConnectRepositoryRequest> validator,
        [FromServices] IRepositoryAccessCheck access, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        // FR-02 (PL-11): with the real GitHub reader, the App installation must be able to read the repository first.
        if (await access.CheckAccessAsync(request.Owner, request.Name, ct) is { } reason)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Repository not accessible", detail: reason);
        }

        var repository = await catalog.ConnectRepositoryAsync(id, request.Owner, request.Name, request.DefaultBranch, request.InstallationId, ct);
        return CreatedAtAction(nameof(RepositoriesController.Get), "Repositories", new { id = repository.Id }, repository);
    }
}

[ApiController]
[Route("api/v1/repositories")]
public sealed class RepositoriesController(CatalogQueries catalog) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType<RepositoryDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(404)]
    public async Task<RepositoryDto> Get(Guid id, CancellationToken ct) => await catalog.GetRepositoryAsync(id, ct);

    /// <summary>Disconnects the repository from Sentinel. Nothing changes on GitHub.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    public async Task<IActionResult> Disconnect(Guid id, CancellationToken ct)
    {
        await catalog.DisconnectRepositoryAsync(id, ct);
        return NoContent();
    }
}
