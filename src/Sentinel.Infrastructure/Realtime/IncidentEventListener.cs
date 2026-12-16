using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Realtime;

/// <summary>Pushes a stored event to connected clients. Implemented in the API with SignalR.</summary>
public interface IIncidentEventBroadcaster
{
    Task BroadcastAsync(IncidentEventEnvelope envelope, CancellationToken ct);
}

/// <summary>
/// LISTENs on <see cref="PersistingEventPublisher.Channel"/>, loads each committed event and hands it to the
/// broadcaster in commit order. Broadcast failures are logged, never thrown: the database is the source of truth and
/// clients catch up through GET /timeline?afterSequence (deep-end O8, R1). Notifications missed while the listener
/// reconnects are recovered the same way.
/// </summary>
public sealed partial class IncidentEventListener(
    IDbContextFactory<SentinelDbContext> contexts,
    IIncidentEventBroadcaster broadcaster,
    ILogger<IncidentEventListener> logger) : BackgroundService
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);

    private readonly Channel<(Guid Incident, int Sequence)> _queue = System.Threading.Channels.Channel.CreateUnbounded<(Guid, int)>(new() { SingleReader = true });
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the first LISTEN succeeded (tests wait on it).</summary>
    public Task Ready => _ready.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pump = PumpAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogListenFailed(logger, ex);
                await Task.Delay(ReconnectDelay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        _queue.Writer.TryComplete();
        await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        string connectionString;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            connectionString = db.Database.GetConnectionString()!;
        }

        // A dedicated, unpooled connection: LISTEN state must not leak into the pool.
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, KeepAlive = 30 };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        connection.Notification += (_, args) =>
        {
            var parts = args.Payload.Split(':');
            if (parts.Length == 2 && Guid.TryParse(parts[0], out var incident) && int.TryParse(parts[1], out var sequence))
            {
                _queue.Writer.TryWrite((incident, sequence));
            }
        };

        await using (var listen = new NpgsqlCommand($"LISTEN {PersistingEventPublisher.Channel}", connection))
        {
            await listen.ExecuteNonQueryAsync(ct);
        }

        _ready.TrySetResult();
        while (!ct.IsCancellationRequested)
        {
            await connection.WaitAsync(ct);
        }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        await foreach (var (incident, sequence) in _queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                var envelope = await LoadAsync(incident, sequence, ct);
                if (envelope is not null)
                {
                    await broadcaster.BroadcastAsync(envelope, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogBroadcastFailed(logger, incident, sequence, ex);
            }
        }
    }

    private async Task<IncidentEventEnvelope?> LoadAsync(Guid incident, int sequence, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.IncidentEvents.AsNoTracking()
            .Where(e => e.IncidentId == incident && e.Sequence == sequence)
            .Join(db.Incidents, e => e.IncidentId, i => i.Id, (e, i) => new { i.Key, e.Type, e.Payload, e.CreatedAt })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        using var payload = JsonDocument.Parse(row.Payload);
        return new IncidentEventEnvelope(incident, row.Key, sequence, row.Type, row.CreatedAt, payload.RootElement.Clone());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Incident event listener lost its connection; reconnecting")]
    private static partial void LogListenFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Broadcast of incident {IncidentId} event {Sequence} failed; clients recover via the timeline")]
    private static partial void LogBroadcastFailed(ILogger logger, Guid incidentId, int sequence, Exception ex);
}
