using System.Text.Json;
using System.Text.Json.Nodes;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class EfIncidentStoreTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);
    private static readonly string[] JsonTextFields = ["Content", "Input", "Output", "Report", "Payload"];

    [Fact]
    [Trait("Id", "PL-T04")]
    [Trait("Category", "Integration")]
    public async Task SaveAsync_FullAggregate_ReloadsIdentically()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var serviceId = (await SchemaTests.SeedIncidentAsync(cs, ct)).ServiceId;
        var store = new EfIncidentStore(PostgresFixture.CreateFactory(cs));
        var incident = BuildAggregate(serviceId);

        await store.SaveAsync(incident, ct);
        var loaded = await store.GetAsync(incident.Id, ct);

        loaded.ShouldNotBeNull();
        loaded.RowVersion.ShouldBe(incident.RowVersion);
        loaded.RowVersion.ShouldNotBe(0u);
        Snapshot(loaded).ShouldBe(Snapshot(incident));

        // A reloaded aggregate saves again without tripping the append-only check (jsonb text differs, JSON does not).
        loaded.TransitionTo(IncidentState.Diagnosing);
        await store.SaveAsync(loaded, ct);
        (await store.GetAsync(incident.Id, ct))!.State.ShouldBe(IncidentState.Diagnosing);
    }

    [Fact]
    [Trait("Id", "PL-T05")]
    [Trait("Category", "Integration")]
    public async Task SaveAsync_ConcurrentStatusUpdates_ExactlyOneSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var serviceId = (await SchemaTests.SeedIncidentAsync(cs, ct)).ServiceId;
        var incident = BuildAggregate(serviceId);
        await new EfIncidentStore(PostgresFixture.CreateFactory(cs)).SaveAsync(incident, ct);

        // Two independent store instances stand in for two scopes / two workers.
        var storeA = new EfIncidentStore(PostgresFixture.CreateFactory(cs));
        var storeB = new EfIncidentStore(PostgresFixture.CreateFactory(cs));
        var a = (await storeA.GetAsync(incident.Id, ct))!;
        var b = (await storeB.GetAsync(incident.Id, ct))!;
        a.TransitionTo(IncidentState.Diagnosing);
        b.TransitionTo(IncidentState.Escalated);

        var results = await Task.WhenAll(TrySave(storeA, a, ct), TrySave(storeB, b, ct));

        results.Count(r => r is null).ShouldBe(1);
        results.Count(r => r is ConcurrencyException).ShouldBe(1);
        var winner = results[0] is null ? IncidentState.Diagnosing : IncidentState.Escalated;
        (await storeA.GetAsync(incident.Id, ct))!.State.ShouldBe(winner);
    }

    private static async Task<Exception?> TrySave(EfIncidentStore store, Incident incident, CancellationToken ct)
    {
        try
        {
            await store.SaveAsync(incident, ct);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static Incident BuildAggregate(Guid serviceId)
    {
        var id = Guid.NewGuid();
        var incident = new Incident
        {
            Id = id, Key = "INC-" + Random.Shared.Next(10_000, 99_999), ServiceId = serviceId,
            Title = "payments-api error rate 42.8% in production", Severity = Severity.Critical,
            State = IncidentState.Investigating, Fingerprint = "payments-api:ErrorRate", StartedAt = T0, LastSequence = 17,
        };
        for (var i = 0; i < 9; i++)
        {
            incident.Evidence.Add(new EvidenceItem(Guid.NewGuid(), id, (EvidenceType)(i % 6), i % 2 == 0 ? "prometheus" : "postgres:TelemetryLogs",
                $"toolu_{i:00}", $$"""{ "value": {{i * 7.25}}, "series": [1, 2, {"nested": "é ✓"}], "big": 98765432109876543 }""", T0.AddSeconds(i)));
        }

        var investigation = new Investigation { Id = Guid.NewGuid(), IncidentId = id, Status = InvestigationStatus.Completed, StartedAt = T0, CompletedAt = T0.AddMinutes(2) };
        string[] agents = ["Investigation", "Diagnosis", "CodeAnalysis", "Remediation"];
        for (var i = 0; i < agents.Length; i++)
        {
            investigation.AgentRuns.Add(new AgentRun
            {
                Id = Guid.NewGuid(), InvestigationId = investigation.Id, Agent = agents[i], Status = AgentRunStatus.Succeeded,
                Model = "replay", Input = $$"""{"prompt":"step {{i}}","tools":["query_metrics"]}""", Output = """{"answer":{"ok":true}}""",
                InputTokens = 1200 + i, OutputTokens = 300 + i, DurationMs = 4000 + i, StartedAt = T0.AddSeconds(20 * i),
            });
        }

        incident.Investigations.Add(investigation);
        FindingKind[] kinds = [FindingKind.Hypothesis, FindingKind.RootCause, FindingKind.CodeLocation];
        for (var i = 0; i < kinds.Length; i++)
        {
            incident.Findings.Add(new Finding
            {
                Id = Guid.NewGuid(), IncidentId = id, AgentRunId = investigation.AgentRuns[i + 1].Id, Kind = kinds[i],
                Description = $"finding {i}", Confidence = 0.75m + (i * 0.1m), Disproof = i == 0 ? "pool < 50%" : null,
                EvidenceIds = incident.Evidence.Skip(i * 3).Take(3).Select(e => e.Id).ToList(),
            });
        }

        var remediation = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = id, Kind = RemediationKind.CodePatch, BranchName = "sentinel/fix-" + incident.Key,
            Diff = "diff --git a/x b/x\n+using var conn = ...", Explanation = "Dispose the connection", Risks = "Low",
            Attempt = 1, Status = RemediationStatus.Validated, CreatedAt = T0.AddMinutes(3),
        };
        remediation.ValidationRuns.Add(new ValidationRun
        {
            Id = Guid.NewGuid(), RemediationId = remediation.Id, Outcome = ValidationOutcome.Passed, Passed = 48, Failed = 0,
            Report = """{"tests":[{"name":"t1","outcome":"Passed"}]}""", Logs = "ok", DurationMs = 41000, ExecutedAt = T0.AddMinutes(4),
        });
        incident.Remediations.Add(remediation);
        return incident;
    }

    /// <summary>Aggregate as canonical JSON: RowVersion ignored, arrays of entities sorted by Id, JSON text fields parsed.</summary>
    private static string Snapshot(Incident incident)
    {
        var node = JsonSerializer.SerializeToNode(incident)!.AsObject();
        node.Remove(nameof(Incident.RowVersion));
        return Canonical(node)!.ToJsonString();
    }

    private static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
            KeyValuePair.Create(p.Key, JsonTextFields.Contains(p.Key) && p.Value is JsonValue v && v.TryGetValue<string>(out var text)
                ? Canonical(JsonNode.Parse(text))
                : Canonical(p.Value)))),
        JsonArray arr => new JsonArray(arr.Select(Canonical)
            .OrderBy(n => n is JsonObject o && o.TryGetPropertyValue("Id", out var idNode) ? idNode!.ToJsonString() : n?.ToJsonString(), StringComparer.Ordinal)
            .ToArray()),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };
}
