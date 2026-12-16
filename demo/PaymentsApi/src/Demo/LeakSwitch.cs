using PaymentsApi.Services;

namespace PaymentsApi.Demo;

/// <summary>
/// The demo's bug toggle. When enabled, a share of payments (<see cref="Rate"/>) run with
/// <see cref="FeatureFlags.LeakConnections"/> on, which takes the leaking path in PaymentProcessor.
/// A partial rate gives a pool chart that climbs over about 100 s instead of falling off a cliff
/// (deep-end T12): at 20 requests a second, 0.05 leaks one connection a second.
/// </summary>
public sealed class LeakSwitch
{
    public const string EnabledKey = "PAYMENTS_LEAK_CONNECTIONS";
    public const string RateKey = "PAYMENTS_LEAK_RATE";
    public const double DefaultRate = 0.05;

    /// <summary>Used when <see cref="EnabledKey"/> is not set. demo/tools/bug.patch turns it on for a rehearsal.</summary>
    public const bool DefaultEnabled = false;

    private readonly Lock _gate = new();
    private bool _enabled;
    private double _rate;

    public LeakSwitch(bool enabled, double rate)
    {
        Set(enabled, rate);
    }

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
    }

    public double Rate
    {
        get { lock (_gate) return _rate; }
    }

    public static LeakSwitch FromConfiguration(IConfiguration configuration)
    {
        var enabledText = configuration[EnabledKey];
        var enabled = DefaultEnabled;
        if (!string.IsNullOrWhiteSpace(enabledText) && !bool.TryParse(enabledText, out enabled))
        {
            throw new InvalidOperationException($"{EnabledKey} must be true or false.");
        }

        var rateText = configuration[RateKey];
        var rate = DefaultRate;
        if (!string.IsNullOrWhiteSpace(rateText) &&
            !double.TryParse(rateText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rate))
        {
            throw new InvalidOperationException($"{RateKey} must be a number between 0 and 1.");
        }

        return new LeakSwitch(enabled, rate);
    }

    public void Set(bool enabled, double rate)
    {
        if (double.IsNaN(rate) || rate < 0 || rate > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rate), rate, "The leak rate must be between 0 and 1.");
        }

        lock (_gate)
        {
            _enabled = enabled;
            _rate = rate;
        }
    }

    /// <summary>Decides, per payment, whether this one takes the leaking path.</summary>
    public FeatureFlags NextFlags()
    {
        lock (_gate)
        {
            var leak = _enabled && _rate > 0 && (_rate >= 1 || Random.Shared.NextDouble() < _rate);
            return new FeatureFlags { LeakConnections = leak };
        }
    }
}
