using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Realtime;

namespace Sentinel.Api.Hubs;

/// <summary>
/// /hubs/incidents (SRS 10.2-10.3, FR-21). Clients join groups; the server pushes each stored event twice: as a
/// method named after the event type (e.g. "FindingCreated") and as the generic "IncidentEvent", both with the
/// SRS 10.3 envelope as the only argument.
/// </summary>
[Authorize] // JWT from the Authorization header or, for WebSockets, the access_token query string (PL-06).
public sealed class IncidentHub(UserConnections connections) : Hub
{
    public const string Path = "/hubs/incidents";
    public const string OverviewGroup = "overview";
    public const string GenericMethod = "IncidentEvent";

    public static string IncidentGroup(Guid incidentId) => $"incident:{incidentId}";

    public override Task OnConnectedAsync()
    {
        connections.Add(Context);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public Task JoinIncident(Guid incidentId) => Groups.AddToGroupAsync(Context.ConnectionId, IncidentGroup(incidentId));

    public Task LeaveIncident(Guid incidentId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, IncidentGroup(incidentId));

    public Task JoinOverview() => Groups.AddToGroupAsync(Context.ConnectionId, OverviewGroup);

    public Task LeaveOverview() => Groups.RemoveFromGroupAsync(Context.ConnectionId, OverviewGroup);
}

/// <summary>SignalR side of the outbox doorbell: incident group always, overview group for lifecycle events.</summary>
public sealed class SignalRIncidentEventBroadcaster(IHubContext<IncidentHub> hub) : IIncidentEventBroadcaster
{
    private static readonly HashSet<string> OverviewTypes =
    [
        IncidentEventTypes.IncidentDetected, IncidentEventTypes.IncidentStateChanged,
        IncidentEventTypes.IncidentResolved, IncidentEventTypes.IncidentEscalated,
    ];

    public async Task BroadcastAsync(IncidentEventEnvelope envelope, CancellationToken ct)
    {
        var group = hub.Clients.Group(IncidentHub.IncidentGroup(envelope.IncidentId));
        await group.SendAsync(envelope.Type, envelope, ct);
        await group.SendAsync(IncidentHub.GenericMethod, envelope, ct);
        if (OverviewTypes.Contains(envelope.Type))
        {
            var overview = hub.Clients.Group(IncidentHub.OverviewGroup);
            await overview.SendAsync(envelope.Type, envelope, ct);
            await overview.SendAsync(IncidentHub.GenericMethod, envelope, ct);
        }
    }
}
