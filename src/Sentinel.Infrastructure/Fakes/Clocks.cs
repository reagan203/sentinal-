using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>The real clock.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>A clock tests move by hand.</summary>
public sealed class ManualClock(DateTimeOffset start) : IClock
{
    private readonly Lock _gate = new();
    private DateTimeOffset _now = start;

    public ManualClock() : this(new DateTimeOffset(2026, 11, 28, 14, 31, 5, TimeSpan.Zero)) { }

    public DateTimeOffset UtcNow
    {
        get { lock (_gate) { return _now; } }
    }

    public void Advance(TimeSpan by)
    {
        lock (_gate) { _now += by; }
    }

    public void Set(DateTimeOffset now)
    {
        lock (_gate) { _now = now; }
    }
}
