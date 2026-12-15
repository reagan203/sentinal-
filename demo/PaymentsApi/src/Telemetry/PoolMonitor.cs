using System.Diagnostics.Metrics;

namespace PaymentsApi.Telemetry;

/// <summary>
/// Reads the payments pool's connection counts from Npgsql's own metrics (db.client.connection.count with
/// state=used, and db.client.connection.max). Everything is in memory: the callback never opens a connection,
/// so the gauge keeps reporting while the pool is exhausted (deep-end: gauge callbacks must not query the DB).
/// </summary>
public sealed class PoolMonitor : IDisposable
{
    private const string NpgsqlMeter = "Npgsql";
    private const string CountInstrument = "db.client.connection.count";
    private const string MaxInstrument = "db.client.connection.max";

    private readonly string _poolName;
    private readonly int _configuredMax;
    private readonly MeterListener _listener = new();
    private readonly Lock _gate = new();
    private long _used;
    private long _max;
    private bool _sawMax;

    public PoolMonitor(string poolName, int configuredMax)
    {
        _poolName = poolName;
        _configuredMax = configuredMax;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == NpgsqlMeter && instrument.Name is CountInstrument or MaxInstrument)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => OnMeasurement(instrument, value, tags));
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => OnMeasurement(instrument, value, tags));
        _listener.Start();
    }

    public PoolSnapshot Read()
    {
        lock (_gate)
        {
            _used = 0;
            _max = 0;
            _sawMax = false;
            _listener.RecordObservableInstruments();
            return new PoolSnapshot((int)_used, _sawMax ? (int)_max : _configuredMax);
        }
    }

    public void Dispose() => _listener.Dispose();

    // Called synchronously from RecordObservableInstruments, inside the lock taken by Read.
    private void OnMeasurement(Instrument instrument, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string? pool = null;
        string? state = null;
        foreach (var tag in tags)
        {
            if (tag.Key.EndsWith("pool.name", StringComparison.Ordinal))
            {
                pool = tag.Value as string;
            }
            else if (tag.Key.EndsWith("state", StringComparison.Ordinal))
            {
                state = tag.Value as string;
            }
        }

        if (pool != _poolName)
        {
            return;
        }

        if (instrument.Name == MaxInstrument)
        {
            _max += value;
            _sawMax = true;
        }
        else if (state == "used")
        {
            _used += value;
        }
    }
}

public readonly record struct PoolSnapshot(int InUse, int Max);
