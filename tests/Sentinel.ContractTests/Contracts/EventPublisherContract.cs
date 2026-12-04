using Sentinel.Contracts;
using Sentinel.Domain.Entities;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-10: strictly increasing, gap-free sequence per incident, independent across incidents.</summary>
[Trait("Category", "Contract")]
public abstract class EventPublisherContract
{
    protected abstract Task<IEventPublisher> CreateSutAsync();

    /// <summary>Creates an incident the publisher can attach events to; returns its id.</summary>
    protected virtual Task<Guid> CreateIncidentAsync() => Task.FromResult(Guid.NewGuid());

    protected static IncidentEvent Event(Guid incidentId, string type = IncidentEventTypes.IncidentStateChanged) => new()
    {
        IncidentId = incidentId,
        Type = type,
        Payload = """{"from":"Detected","to":"Investigating","reason":null}""",
        CreatedAt = new DateTimeOffset(2026, 11, 28, 14, 31, 6, TimeSpan.Zero),
    };

    [Fact]
    [Trait("Id", "CT-10")]
    public async Task Publish_TwoIncidentsInterleaved_IndependentSequencesFromOne()
    {
        var sut = await CreateSutAsync();
        var a = await CreateIncidentAsync();
        var b = await CreateIncidentAsync();

        var seqA = new List<long>();
        var seqB = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            seqA.Add(await sut.PublishAsync(Event(a), CancellationToken.None));
            if (i < 3)
            {
                seqB.Add(await sut.PublishAsync(Event(b), CancellationToken.None));
            }
        }

        seqA.ShouldBe([1L, 2, 3, 4, 5]);
        seqB.ShouldBe([1L, 2, 3]);
    }

    [Fact]
    [Trait("Id", "CT-10")]
    public async Task Publish_50InParallel_GapFreeOneTo50()
    {
        var sut = await CreateSutAsync();
        var id = await CreateIncidentAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => sut.PublishAsync(Event(id), CancellationToken.None)));

        results.Order().ShouldBe(Enumerable.Range(1, 50).Select(i => (long)i));
    }

    [Fact]
    [Trait("Id", "CT-10")]
    public async Task Publish_PayloadOver16KB_ThrowsArgumentException()
    {
        var sut = await CreateSutAsync();
        var id = await CreateIncidentAsync();
        var e = Event(id);
        e.Payload = $$"""{"summary":"{{new string('x', 17 * 1024)}}"}""";

        await Should.ThrowAsync<ArgumentException>(() => sut.PublishAsync(e, CancellationToken.None));
    }
}
