using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.Infrastructure.Realtime;

/// <summary>
/// IEventPublisher on Postgres (PL-09; deep-end O3, O8, R2). In one transaction: bump Incidents.LastSequence with
/// UPDATE ... RETURNING (the row lock serialises writers of one incident only), insert the IncidentEvents row and
/// pg_notify the doorbell. NOTIFY is delivered only on commit, so a listener can never see an event that is not
/// stored. The API's <see cref="IncidentEventListener"/> turns the doorbell into a SignalR broadcast, which works
/// the same whether the publisher runs in the API or in the worker.
/// </summary>
public sealed class PersistingEventPublisher(
    IDbContextFactory<SentinelDbContext> contexts,
    IOptions<EventOptions> options,
    IClock clock) : IEventPublisher
{
    public const int MaxPayloadBytes = 16 * 1024;
    public const string Channel = "sentinel_incident_events";

    private readonly Lazy<EventEnvelopeValidator?> _validator = new(() =>
        options.Value.ValidateSchema ? new EventEnvelopeValidator(EventEnvelopeValidator.FindSchema(options.Value.SchemaPath)) : null);

    public async Task<long> PublishAsync(IncidentEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Encoding.UTF8.GetByteCount(e.Payload) > MaxPayloadBytes)
        {
            throw new ArgumentException($"Event payload exceeds {MaxPayloadBytes} bytes; events carry ids and short summaries only (deep-end R2).", nameof(e));
        }

        using var payload = ParsePayload(e.Payload);
        var occurredAt = e.CreatedAt == default ? clock.UtcNow : e.CreatedAt.ToUniversalTime();

        await using var db = await contexts.CreateDbContextAsync(ct);
        var strategy = db.Database.CreateExecutionStrategy();
        var sequence = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            var transaction = (NpgsqlTransaction)tx.GetDbTransaction();

            int next;
            string key;
            await using (var bump = new NpgsqlCommand(
                """UPDATE "Incidents" SET "LastSequence" = "LastSequence" + 1 WHERE "Id" = @id RETURNING "LastSequence", "Key" """, connection, transaction))
            {
                bump.Parameters.AddWithValue("id", e.IncidentId);
                await using var reader = await bump.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                {
                    throw new NotFoundException("Incident", e.IncidentId);
                }

                next = reader.GetInt32(0);
                key = reader.GetString(1);
            }

            if (_validator.Value is { } validator &&
                validator.Validate(new IncidentEventEnvelope(e.IncidentId, key, next, e.Type, occurredAt, payload.RootElement)) is { } error)
            {
                throw new ArgumentException($"Event {e.Type} does not match contracts/events.schema.json: {error}", nameof(e));
            }

            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO "IncidentEvents" ("IncidentId", "Sequence", "Type", "Payload", "CreatedAt")
                VALUES (@incident, @sequence, @type, @payload, @createdAt) RETURNING "Id"
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("incident", e.IncidentId);
                insert.Parameters.AddWithValue("sequence", next);
                insert.Parameters.AddWithValue("type", e.Type);
                insert.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, e.Payload);
                insert.Parameters.AddWithValue("createdAt", occurredAt);
                e.Id = (long)(await insert.ExecuteScalarAsync(ct))!;
            }

            await using (var notify = new NpgsqlCommand("SELECT pg_notify(@channel, @message)", connection, transaction))
            {
                notify.Parameters.AddWithValue("channel", Channel);
                notify.Parameters.AddWithValue("message", $"{e.IncidentId}:{next}");
                await notify.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return next;
        });

        e.Sequence = sequence;
        e.CreatedAt = occurredAt;
        PlatformMetrics.EventPublished(e.Type);
        return sequence;
    }

    private static JsonDocument ParsePayload(string payload)
    {
        try
        {
            var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new ArgumentException("Event payload must be a JSON object.", nameof(payload));
            }

            return doc;
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Event payload is not valid JSON.", nameof(payload), ex);
        }
    }
}
