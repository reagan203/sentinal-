using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Realtime;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Realtime;

[Collection(PostgresCollection.Name)]
public sealed class RealtimeTests(PostgresFixture postgres)
{
    private static readonly Dictionary<string, string?> RealEvents = new()
    {
        ["Sentinel:Adapters:Events"] = "Real",
        ["Sentinel:Events:ValidateSchema"] = "true",
    };

    [Fact]
    [Trait("Id", "PL-T10")]
    [Trait("Category", "Integration")]
    public async Task Hub_TwoClientsInDifferentIncidentGroups_EachReceivesOnlyItsOwnEventsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var incidentA = await SchemaTests.SeedIncidentAsync(cs, ct);
        var incidentB = await SchemaTests.SeedIncidentAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs, RealEvents);
        await using var clientA = await ConnectAsync(api, ct);
        await using var clientB = await ConnectAsync(api, ct);
        var receivedA = Record(clientA);
        var receivedB = Record(clientB);
        await clientA.InvokeAsync("JoinIncident", incidentA.Id, ct);
        await clientB.InvokeAsync("JoinIncident", incidentB.Id, ct);
        await api.Services.GetRequiredService<IncidentEventListener>().Ready.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var publisher = api.Services.GetRequiredService<IEventPublisher>();

        for (var i = 0; i < 5; i++)
        {
            await publisher.PublishAsync(StateChanged(incidentA.Id), ct);
            if (i < 3)
            {
                await publisher.PublishAsync(StateChanged(incidentB.Id), ct);
            }
        }

        await WaitUntil(() => receivedA.Count >= 5 && receivedB.Count >= 3, ct);
        await Task.Delay(300, ct); // nothing extra may arrive
        receivedA.Select(e => e.Sequence).ShouldBe([1L, 2, 3, 4, 5]);
        receivedA.ShouldAllBe(e => e.IncidentId == incidentA.Id && e.IncidentKey == incidentA.Key);
        receivedB.Select(e => e.Sequence).ShouldBe([1L, 2, 3]);
        receivedB.ShouldAllBe(e => e.IncidentId == incidentB.Id);
    }

    [Fact]
    [Trait("Id", "PL-T11")]
    [Trait("Category", "Integration")]
    public async Task Hub_EventReceived_IsAlreadyPersisted()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var incident = await SchemaTests.SeedIncidentAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs, RealEvents);
        await using var client = await ConnectAsync(api, ct);
        var checks = new ConcurrentQueue<(long Sequence, bool Persisted)>();
        client.On<IncidentEventEnvelope>("IncidentStateChanged", async e =>
        {
            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""SELECT count(*) FROM "IncidentEvents" WHERE "IncidentId" = @i AND "Sequence" = @s""", conn);
            cmd.Parameters.AddWithValue("i", e.IncidentId);
            cmd.Parameters.AddWithValue("s", (int)e.Sequence);
            checks.Enqueue((e.Sequence, (long)(await cmd.ExecuteScalarAsync())! == 1));
        });
        await client.InvokeAsync("JoinIncident", incident.Id, ct);
        await api.Services.GetRequiredService<IncidentEventListener>().Ready.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var publisher = api.Services.GetRequiredService<IEventPublisher>();

        for (var i = 0; i < 3; i++)
        {
            await publisher.PublishAsync(StateChanged(incident.Id), ct);
        }

        await WaitUntil(() => checks.Count >= 3, ct);
        checks.ShouldAllBe(c => c.Persisted);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DevReplay_Inc1042Fixture_Stores64EventsGapFreeAndSchemaValid()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs, RealEvents, environment: "Development");
        using var http = api.CreateClient();

        using var response = await http.PostAsync("/api/v1/dev/replay/INC-1042?speed=1000", null, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var sequences = new List<int>();
        await WaitUntil(async () =>
        {
            sequences = await ReadSequencesAsync(cs, ct);
            return sequences.Count >= 64;
        }, ct, TimeSpan.FromSeconds(30));
        sequences.ShouldBe(Enumerable.Range(1, 64));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DevReplay_OutsideDevelopment_Returns404()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), RealEvents);
        using var http = api.CreateClient();
        using var response = await http.PostAsync("/api/v1/dev/replay/INC-1042", null, ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static IncidentEvent StateChanged(Guid incidentId) => new()
    {
        IncidentId = incidentId,
        Type = IncidentEventTypes.IncidentStateChanged,
        Payload = """{"from":"Detected","to":"Investigating","reason":null}""",
        CreatedAt = new DateTimeOffset(2026, 11, 28, 14, 31, 6, TimeSpan.Zero),
    };

    private static async Task<HubConnection> ConnectAsync(SentinelApiFactory api, CancellationToken ct)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, "hubs/incidents"), o =>
            {
                o.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(api.TokenFor(Sentinel.Domain.UserRole.Viewer));
                o.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        await connection.StartAsync(ct);
        return connection;
    }

    private static ConcurrentQueue<IncidentEventEnvelope> Record(HubConnection connection)
    {
        var received = new ConcurrentQueue<IncidentEventEnvelope>();
        connection.On<IncidentEventEnvelope>("IncidentEvent", received.Enqueue);
        return received;
    }

    private static Task WaitUntil(Func<bool> condition, CancellationToken ct) => WaitUntil(() => Task.FromResult(condition()), ct);

    private static async Task WaitUntil(Func<Task<bool>> condition, CancellationToken ct, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(50, ct);
        }
    }

    private static async Task<List<int>> ReadSequencesAsync(string cs, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""SELECT "Sequence" FROM "IncidentEvents" ORDER BY "Sequence" """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<int>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(reader.GetInt32(0));
        }

        return list;
    }
}
