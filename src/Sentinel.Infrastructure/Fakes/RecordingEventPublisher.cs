using System.Text;
using Sentinel.Contracts;
using Sentinel.Domain.Entities;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>Records events and assigns a strictly increasing, gap-free sequence per incident starting at 1.</summary>
public sealed class RecordingEventPublisher : IEventPublisher
{
    public const int MaxPayloadBytes = 16 * 1024;
    private readonly Dictionary<Guid, int> _sequences = [];
    private readonly List<IncidentEvent> _events = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<IncidentEvent> Events
    {
        get { lock (_gate) { return _events.ToList(); } }
    }

    public Task<long> PublishAsync(IncidentEvent e, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(e.Payload) > MaxPayloadBytes)
        {
            throw new ArgumentException($"Event payload exceeds {MaxPayloadBytes} bytes; events carry ids and short summaries only.", nameof(e));
        }

        lock (_gate)
        {
            var next = _sequences.GetValueOrDefault(e.IncidentId) + 1;
            _sequences[e.IncidentId] = next;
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
    }
}
