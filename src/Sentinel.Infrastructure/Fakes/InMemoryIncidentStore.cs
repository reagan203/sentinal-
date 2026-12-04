using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>
/// Thread-safe in-memory IIncidentStore. Stores deep copies, enforces optimistic concurrency through
/// <see cref="Incident.RowVersion"/>, and treats evidence as append-only.
/// </summary>
public sealed class InMemoryIncidentStore : IIncidentStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);
    private readonly Dictionary<Guid, Incident> _incidents = [];
    private readonly Lock _gate = new();
    private uint _version;

    public Task<Incident?> GetAsync(Guid id, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(_incidents.TryGetValue(id, out var stored) ? Clone(stored) : null);
        }
    }

    /// <summary>All stored incidents (copies). Used by fake-backed read paths.</summary>
    public IReadOnlyList<Incident> All()
    {
        lock (_gate)
        {
            return _incidents.Values.Select(Clone).ToList();
        }
    }

    public Task SaveAsync(Incident incident, CancellationToken ct)
    {
        lock (_gate)
        {
            _incidents.TryGetValue(incident.Id, out var stored);
            var expected = stored?.RowVersion ?? 0;
            if (incident.RowVersion != expected)
            {
                throw new ConcurrencyException($"Incident {incident.Id} was modified by another writer (version {incident.RowVersion}, current {expected}).");
            }

            var evidence = MergeEvidence(stored, incident.Evidence);
            var known = evidence.Select(e => e.Id).ToHashSet();
            var missing = incident.Findings.SelectMany(f => f.EvidenceIds).Where(id => !known.Contains(id)).Distinct().ToList();
            if (missing.Count > 0)
            {
                throw new UnknownEvidenceException(incident.Id, missing);
            }

            var copy = Clone(incident);
            copy.Evidence = evidence.Select(CloneEvidence).ToList();
            copy.RowVersion = ++_version;
            _incidents[incident.Id] = copy;
            incident.RowVersion = copy.RowVersion;
            incident.Evidence = evidence.Select(CloneEvidence).ToList();
        }

        return Task.CompletedTask;
    }

    public Task AppendEvidenceAsync(Guid incidentId, IReadOnlyList<EvidenceItem> items, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_incidents.TryGetValue(incidentId, out var stored))
            {
                throw new NotFoundException("Incident", incidentId);
            }

            var ids = stored.Evidence.Select(e => e.Id).ToHashSet();
            foreach (var item in items.Where(i => ids.Add(i.Id)))
            {
                stored.Evidence.Add(CloneEvidence(item));
            }
        }

        return Task.CompletedTask;
    }

    private static List<EvidenceItem> MergeEvidence(Incident? stored, IReadOnlyList<EvidenceItem> incoming)
    {
        var result = stored?.Evidence.ToList() ?? [];
        var byId = result.ToDictionary(e => e.Id);
        foreach (var item in incoming)
        {
            if (byId.TryGetValue(item.Id, out var existing))
            {
                if (!SameEvidence(existing, item))
                {
                    throw new InvalidOperationException($"Evidence is append-only: evidence {item.Id} cannot be changed after save.");
                }

                continue;
            }

            byId[item.Id] = item;
            result.Add(item);
        }

        return result;
    }

    private static bool SameEvidence(EvidenceItem a, EvidenceItem b) =>
        a.IncidentId == b.IncidentId && a.Type == b.Type && a.Source == b.Source && a.ToolCallId == b.ToolCallId &&
        a.Content == b.Content && a.ObservedAt == b.ObservedAt;

    private static EvidenceItem CloneEvidence(EvidenceItem e) =>
        new(e.Id, e.IncidentId, e.Type, e.Source, e.ToolCallId, e.Content, e.ObservedAt);

    private static Incident Clone(Incident i)
    {
        var copy = JsonSerializer.Deserialize<Incident>(JsonSerializer.Serialize(i, Json), Json)!;
        copy.Evidence = i.Evidence.Select(CloneEvidence).ToList();
        return copy;
    }
}
