using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Pipeline;

/// <summary>
/// Stores a verified delivery and enqueues its processing job in ONE transaction (PL-15, deep-end O6): a delivery is
/// never stored without a job, and a duplicate X-GitHub-Delivery stores and enqueues nothing.
/// </summary>
public sealed class WebhookIntake(IDbContextFactory<SentinelDbContext> contexts)
{
    /// <summary>Returns false when the delivery id was already stored (a GitHub redelivery or retry).</summary>
    public async Task<bool> AcceptAsync(string deliveryId, string evt, string rawJson, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO "WebhookDeliveries" ("DeliveryId", "Event", "ReceivedAt", "Status", "RawBody")
            VALUES (@id, @event, now(), 'Received', @body)
            ON CONFLICT ("DeliveryId") DO NOTHING
            RETURNING "DeliveryId"
            """, connection, tx))
        {
            insert.Parameters.AddWithValue("id", deliveryId);
            insert.Parameters.AddWithValue("event", evt);
            insert.Parameters.AddWithValue("body", NpgsqlDbType.Jsonb, rawJson);
            if (await insert.ExecuteScalarAsync(ct) is null)
            {
                return false;
            }
        }

        var payload = JsonSerializer.Serialize(new { deliveryId });
        await JobQueue.InsertAsync(connection, tx, new PendingJob(Guid.NewGuid(), PipelineJobKinds.WebhookProcess, null, payload, null, System.Diagnostics.Activity.Current is { IdFormat: System.Diagnostics.ActivityIdFormat.W3C } a ? a.Id : null), ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
