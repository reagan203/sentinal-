using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Sentinel.Api.Hubs;

/// <summary>
/// The open live connections per user. A token is checked when a connection starts, not while it is open, so ending a
/// user's sessions also has to close these. The client reconnects at once if its new token is valid.
/// </summary>
public sealed class UserConnections
{
    private readonly ConcurrentDictionary<string, (Guid UserId, HubCallerContext Context)> _open = new(StringComparer.Ordinal);

    public void Add(HubCallerContext context)
    {
        if (Guid.TryParse(context.User?.FindFirst("sub")?.Value, out var userId))
        {
            _open[context.ConnectionId] = (userId, context);
        }
    }

    public void Remove(string connectionId) => _open.TryRemove(connectionId, out _);

    public void Abort(Guid userId)
    {
        foreach (var (_, (owner, context)) in _open)
        {
            if (owner == userId)
            {
                context.Abort();
            }
        }
    }
}
