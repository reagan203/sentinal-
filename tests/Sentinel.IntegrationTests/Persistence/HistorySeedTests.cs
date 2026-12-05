using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Realtime;
using Sentinel.IntegrationTests.Infrastructure;

namespace Sentinel.IntegrationTests.Persistence;

/// <summary>PL-02 slice C: five past incidents for the History screen.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class HistorySeedTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Seed_HistoryOn_FiveResolvedIncidents_Idempotent_SchemaValidTimelines()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, history: true, ct);
        await SeedAsync(cs, history: true, ct); // idempotent

        await using var db = PostgresFixture.CreateContext(cs);
        var incidents = await db.Incidents.AsNoTracking().OrderBy(i => i.Key).ToListAsync(ct);
        incidents.Select(i => i.Key).ShouldBe(["INC-1037", "INC-1038", "INC-1039", "INC-1040", "INC-1041"]);
        incidents.ShouldAllBe(i => (i.State == IncidentState.Resolved || i.State == IncidentState.Closed) && i.ResolvedAt > i.StartedAt);

        var validator = new EventEnvelopeValidator(EventEnvelopeValidator.FindSchema(null));
        foreach (var incident in incidents)
        {
            var events = await db.IncidentEvents.AsNoTracking().Where(e => e.IncidentId == incident.Id).OrderBy(e => e.Sequence).ToListAsync(ct);
            events.Select(e => e.Sequence).ShouldBe(Enumerable.Range(1, events.Count), incident.Key);
            incident.LastSequence.ShouldBe(events.Count);
            events[0].Type.ShouldBe(IncidentEventTypes.IncidentDetected);
            events[^1].Type.ShouldBe(IncidentEventTypes.IncidentResolved);
            events.Select(e => e.CreatedAt).ShouldBeInOrder(SortDirection.Ascending);

            // Every state change is an allowed transition, ending where the incident is.
            var state = IncidentState.Detected;
            foreach (var e in events)
            {
                using var payload = JsonDocument.Parse(e.Payload);
                validator.Validate(new IncidentEventEnvelope(incident.Id, incident.Key, e.Sequence, e.Type, e.CreatedAt, payload.RootElement.Clone()))
                    .ShouldBeNull($"{incident.Key} #{e.Sequence} {e.Type}");
                if (e.Type == IncidentEventTypes.IncidentStateChanged)
                {
                    var to = Enum.Parse<IncidentState>(payload.RootElement.GetProperty("to").GetString()!);
                    Enum.Parse<IncidentState>(payload.RootElement.GetProperty("from").GetString()!).ShouldBe(state);
                    Should.NotThrow(() => IncidentTransitions.EnsureAllowed(state, to));
                    state = to;
                }
            }

            state.ShouldBe(incident.State);
        }
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Seed_HistoryOff_NoIncidents()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, history: false, ct);

        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Incidents.CountAsync(ct)).ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-02")]
    public async Task Api_SeededHistory_ReportRendersAndNextIncidentIsInc1042()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, history: true, ct);
        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Approver);

        var report = await http.GetStringAsync("/api/v1/incidents/INC-1038/report", ct);
        report.ShouldContain("# INC-1038: payments-api error rate 31%");
        report.ShouldContain("FeeCalculator.Calculate");
        report.ShouldContain("Attempt 2: CodePatch");

        using var created = await http.PostAsJsonAsync("/api/v1/incidents", new { serviceId = DemoSeeder.ServiceId, title = "payments-api error rate 42.8%", severity = "Critical" }, ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await created.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("key").GetString().ShouldBe("INC-1042");
    }

    private static async Task SeedAsync(string cs, bool history, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [HistorySeed.ConfigKey] = history ? "True" : null,
        }).Build();
        await DemoSeeder.SeedAsync(db, configuration, new ManualClock(), NullLogger.Instance, ct);
    }
}
