using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Realtime;

namespace Sentinel.IntegrationTests.Persistence;

/// <summary>
/// The orchestrator loads an incident, saves, publishes events and saves again on the same copy. Publishing bumps
/// Incidents.LastSequence; that must not count as another writer, and a save must never move LastSequence back.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class IncidentVersionTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task SaveAsync_AfterOwnEventsPublished_SucceedsAndKeepsTheSequence()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var serviceId = (await SchemaTests.SeedIncidentAsync(cs, ct)).ServiceId;
        var factory = PostgresFixture.CreateFactory(cs);
        var store = new EfIncidentStore(factory);
        var events = new PersistingEventPublisher(factory, Options.Create(new EventOptions()), new SystemClock());

        var incident = NewIncident(serviceId);
        await store.SaveAsync(incident, ct);
        await events.PublishAsync(Event(incident.Id), ct);
        await events.PublishAsync(Event(incident.Id), ct);

        incident.TransitionTo(IncidentState.Investigating);
        await store.SaveAsync(incident, ct);

        var stored = (await store.GetAsync(incident.Id, ct))!;
        stored.State.ShouldBe(IncidentState.Investigating);
        stored.LastSequence.ShouldBe(2, "a save must not roll the publisher's sequence back");
        (await events.PublishAsync(Event(incident.Id), ct)).ShouldBe(3L);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SaveAsync_StaleCopyAfterAnotherSave_StillThrows()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var serviceId = (await SchemaTests.SeedIncidentAsync(cs, ct)).ServiceId;
        var store = new EfIncidentStore(PostgresFixture.CreateFactory(cs));
        var incident = NewIncident(serviceId);
        await store.SaveAsync(incident, ct);

        var stale = (await store.GetAsync(incident.Id, ct))!;
        incident.TransitionTo(IncidentState.Investigating);
        await store.SaveAsync(incident, ct);

        stale.Title = "edited by a stale writer";
        await Should.ThrowAsync<ConcurrencyException>(() => store.SaveAsync(stale, ct));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SaveAsync_NewEvidenceOnASavedIncident_IsInsertedWithItsFinding()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var serviceId = (await SchemaTests.SeedIncidentAsync(cs, ct)).ServiceId;
        var store = new EfIncidentStore(PostgresFixture.CreateFactory(cs));
        var incident = NewIncident(serviceId);
        await store.SaveAsync(incident, ct);

        var evidence = new EvidenceItem(Guid.NewGuid(), incident.Id, EvidenceType.CodeRef, "github", "call-code-1",
            """{"file":"PaymentRepository.cs","line":42}""", DateTimeOffset.UtcNow);
        incident.Evidence.Add(evidence);
        incident.Findings.Add(new Finding
        {
            Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = FindingKind.RootCause, Description = "Connection never disposed",
            Confidence = 0.9m, EvidenceIds = [evidence.Id],
        });
        await store.SaveAsync(incident, ct);

        var stored = (await store.GetAsync(incident.Id, ct))!;
        stored.Evidence.Select(e => e.Id).ShouldBe([evidence.Id]);
        stored.Findings.Single().EvidenceIds.ShouldBe([evidence.Id]);
    }

    private static Incident NewIncident(Guid serviceId) => new()
    {
        Id = Guid.NewGuid(), Key = $"INC-{Random.Shared.Next(100_000, 999_999)}", ServiceId = serviceId,
        Title = "payments-api error rate 42%", Severity = Severity.Critical, State = IncidentState.Detected,
        Fingerprint = "payments-api:version-test", StartedAt = DateTimeOffset.UtcNow,
    };

    private static IncidentEvent Event(Guid incidentId) => new()
    {
        IncidentId = incidentId, Type = IncidentEventTypes.IncidentStateChanged, Payload = """{"from":"Detected","to":"Investigating"}""",
    };
}
