using Sentinel.Domain;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Contracts;

namespace Sentinel.Api.Controllers;

/// <summary>[EXT] Development only: enqueue a job by hand (scripts/kill-worker-test.ps1). Returns 404 outside Development.</summary>
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/v1/dev/jobs")]
[AllowAnonymous] // Development only.
public sealed class DevJobsController(IWebHostEnvironment environment, IJobScheduler scheduler) : ControllerBase
{
    private const int MaxDelaySeconds = 24 * 60 * 60;

    public sealed record EnqueueJobRequest(string Kind, Guid? IncidentId, JsonElement? Payload, int DelaySeconds = 0);

    [HttpPost]
    public async Task<IActionResult> Enqueue(EnqueueJobRequest request, CancellationToken ct)
    {
        if (!environment.IsDevelopment())
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(request.Kind) || request.Kind.Length > FieldLimits.JobKind || request.DelaySeconds is < 0 or > MaxDelaySeconds)
        {
            return Problem(statusCode: 400, title: "Invalid job", detail: $"kind is required (max {FieldLimits.JobKind} chars); delaySeconds must be 0..{MaxDelaySeconds}.");
        }

        DateTimeOffset? notBefore = request.DelaySeconds > 0 ? DateTimeOffset.UtcNow.AddSeconds(request.DelaySeconds) : null;
        var id = await scheduler.EnqueueAsync(request.Kind, request.IncidentId, request.Payload, notBefore, ct);
        return Accepted(new { id, request.Kind, request.IncidentId, notBefore });
    }
}
