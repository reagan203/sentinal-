using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Realtime;

namespace Sentinel.Api.Controllers;

/// <summary>
/// [EXT] Development only: replays fixtures/inc-1042/events.json through the real publisher so the UI sees real
/// SignalR traffic without the orchestrator. Returns 404 outside Development.
/// </summary>
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/v1/dev/replay")]
[AllowAnonymous] // Development and Fixture only; any other environment answers 404.
public sealed partial class DevReplayController(
    IWebHostEnvironment environment,
    IDbContextFactory<SentinelDbContext> contexts,
    PersistingEventPublisher publisher,
    IHostApplicationLifetime lifetime,
    IConfiguration configuration,
    ILogger<DevReplayController> logger) : ControllerBase
{
    [HttpPost("{incidentKey}")]
    public async Task<IActionResult> Replay(string incidentKey, [FromQuery] double speed = 10, CancellationToken ct = default)
    {
        // Development, and Fixture mode (PL-20): the third demo fallback replays INC-1042 into the UI.
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Fixture"))
        {
            return NotFound();
        }

        if (!IncidentKey().IsMatch(incidentKey))
        {
            return Problem(statusCode: 400, title: "Invalid incident key", detail: "Expected a key like INC-1042.");
        }

        if (speed <= 0)
        {
            return Problem(statusCode: 400, title: "Invalid speed", detail: "speed must be greater than 0.");
        }

        var path = Path.Combine(FixturePaths.Resolve(configuration["Sentinel:Fixtures:Path"]), incidentKey.ToLowerInvariant(), "events.json");
        if (!System.IO.File.Exists(path))
        {
            return Problem(statusCode: 404, title: "No fixture", detail: $"There is no event fixture for {incidentKey}.");
        }

        using var fixture = JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(path, ct));
        var root = fixture.RootElement;
        if (!string.Equals(root.GetProperty("incidentKey").GetString(), incidentKey, StringComparison.OrdinalIgnoreCase))
        {
            return Problem(statusCode: 404, title: "No fixture", detail: $"There is no event fixture for {incidentKey}.");
        }

        var incidentId = root.GetProperty("incidentId").GetGuid();
        var events = root.GetProperty("events").EnumerateArray()
            .Select(e => (OffsetMs: e.GetProperty("offsetMs").GetInt64(), Type: e.GetProperty("type").GetString()!, Payload: e.GetProperty("payload").GetRawText()))
            .ToList();
        var serviceId = events.Select(e => JsonDocument.Parse(e.Payload).RootElement)
            .Select(p => p.TryGetProperty("serviceId", out var s) ? s.GetGuid() : Guid.Empty)
            .FirstOrDefault(g => g != Guid.Empty);
        await EnsureIncidentAsync(incidentId, incidentKey.ToUpperInvariant(), serviceId == Guid.Empty ? Guid.NewGuid() : serviceId, ct);

        // Runs after the response; stops with the host.
        var stopping = lifetime.ApplicationStopping;
        _ = Task.Run(async () =>
        {
            var start = DateTimeOffset.UtcNow;
            try
            {
                foreach (var (offsetMs, type, payload) in events)
                {
                    var due = start.AddMilliseconds(offsetMs / speed) - DateTimeOffset.UtcNow;
                    if (due > TimeSpan.Zero)
                    {
                        await Task.Delay(due, stopping);
                    }

                    await publisher.PublishAsync(new IncidentEvent { IncidentId = incidentId, Type = type, Payload = payload }, stopping);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogReplayFailed(logger, incidentKey, ex);
            }
        }, CancellationToken.None);

        return Accepted(new { incidentId, incidentKey, events = events.Count, speed });
    }

    private async Task EnsureIncidentAsync(Guid incidentId, string key, Guid serviceId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Incidents.AnyAsync(i => i.Id == incidentId, ct))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct))
        {
            var project = new Project { Id = Guid.NewGuid(), Name = "Demo (replay)", CreatedAt = now };
            project.Services.Add(new Service { Id = serviceId, ProjectId = project.Id, Name = "payments-api-replay-" + serviceId.ToString("N")[..6], Language = "csharp", CreatedAt = now });
            db.Projects.Add(project);
        }

        db.Incidents.Add(new Incident
        {
            Id = incidentId, Key = key, ServiceId = serviceId, Title = "payments-api error rate 42.8% in production (replay)",
            Severity = Severity.Critical, State = IncidentState.Detected, Fingerprint = "payments-api:ErrorRate", StartedAt = now,
        });
        await db.SaveChangesAsync(ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex("^INC-[0-9]{1,9}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex IncidentKey();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Replay of {IncidentKey} stopped")]
    private static partial void LogReplayFailed(ILogger logger, string incidentKey, Exception ex);
}
