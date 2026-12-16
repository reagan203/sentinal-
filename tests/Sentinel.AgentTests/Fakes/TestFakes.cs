using System.Text;
using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Fakes;

public sealed class ManualClock(DateTimeOffset start) : IClock
{
    private DateTimeOffset _now = start;
    public ManualClock() : this(new DateTimeOffset(2026, 11, 28, 14, 31, 5, TimeSpan.Zero)) { }
    public DateTimeOffset UtcNow => _now;
    public void Advance(TimeSpan by) => _now += by;
    public void Set(DateTimeOffset t) => _now = t;
}

public sealed class InMemoryIncidentStore : IIncidentStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);
    private readonly Dictionary<Guid, Incident> _incidents = [];
    private uint _version;

    public Task<Incident?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(_incidents.TryGetValue(id, out var s) ? Clone(s) : null);

    public IReadOnlyList<Incident> All() => _incidents.Values.Select(Clone).ToList();

    public Task SaveAsync(Incident incident, CancellationToken ct)
    {
        _incidents.TryGetValue(incident.Id, out var stored);
        if (incident.RowVersion != (stored?.RowVersion ?? 0))
            throw new ConcurrencyException($"Stale version on {incident.Id}");

        var copy = Clone(incident);
        copy.RowVersion = ++_version;
        _incidents[incident.Id] = copy;
        incident.RowVersion = copy.RowVersion;
        return Task.CompletedTask;
    }

    public Task AppendEvidenceAsync(Guid incidentId, IReadOnlyList<EvidenceItem> items, CancellationToken ct)
    {
        if (!_incidents.TryGetValue(incidentId, out var stored))
            throw new NotFoundException("Incident", incidentId);
        var ids = stored.Evidence.Select(e => e.Id).ToHashSet();
        foreach (var item in items.Where(i => ids.Add(i.Id)))
            stored.Evidence.Add(CloneEvidence(item));
        return Task.CompletedTask;
    }

    private static Incident Clone(Incident i)
    {
        var copy = JsonSerializer.Deserialize<Incident>(JsonSerializer.Serialize(i, Json), Json)!;
        copy.Evidence = i.Evidence.Select(CloneEvidence).ToList();
        return copy;
    }

    private static EvidenceItem CloneEvidence(EvidenceItem e)
        => new(e.Id, e.IncidentId, e.Type, e.Source, e.ToolCallId, e.Content, e.ObservedAt);
}

public sealed class RecordingEventPublisher : IEventPublisher
{
    private readonly Dictionary<Guid, int> _seqs = [];
    private readonly List<IncidentEvent> _events = [];
    public IReadOnlyList<IncidentEvent> Events => _events.ToList();

    public Task<long> PublishAsync(IncidentEvent e, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(e.Payload) > 16 * 1024)
            throw new ArgumentException("Payload too large");
        var next = _seqs.GetValueOrDefault(e.IncidentId) + 1;
        _seqs[e.IncidentId] = next;
        e.Sequence = next;
        _events.Add(new IncidentEvent
        {
            Id = _events.Count + 1,
            IncidentId = e.IncidentId,
            Sequence = next,
            Type = e.Type,
            Payload = e.Payload,
            CreatedAt = e.CreatedAt,
        });
        return Task.FromResult((long)next);
    }

    public IEnumerable<IncidentEvent> OfType(string type) => Events.Where(e => e.Type == type);
}

public sealed class NullJobScheduler : IJobScheduler
{
    public List<(string Kind, Guid? IncidentId, DateTimeOffset? NotBefore)> Scheduled { get; } = [];

    public Task<Guid> EnqueueAsync(string kind, Guid? incidentId, JsonElement? payload, DateTimeOffset? notBefore, CancellationToken ct)
    {
        Scheduled.Add((kind, incidentId, notBefore));
        return Task.FromResult(Guid.NewGuid());
    }
}

public static class IncidentFactory
{
    public static Incident Make(string key = "INC-1042", IncidentState state = IncidentState.Detected)
        => new()
        {
            Id = Guid.NewGuid(),
            Key = key,
            State = state,
            Title = "Test incident",
            ServiceId = Guid.NewGuid(),
            StartedAt = DateTimeOffset.UtcNow,
        };

    public static AgentContext MakeCtx(Guid? incidentId = null) => new(
        IncidentId: incidentId ?? Guid.NewGuid(),
        ServiceName: "payments-api",
        RepositoryId: "5e6d0a2b-0000-4000-8000-000000000301",
        Evidence: [],
        PreviousFindings: [],
        Attempt: 1,
        Project: Payments);

    public static readonly CodeProject Payments = new("demo/PaymentsApi", ["src", "tests"], "sentinel-sandbox-payments:current", "Payments");
}
