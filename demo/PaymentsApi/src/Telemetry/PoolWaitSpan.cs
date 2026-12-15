using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace PaymentsApi.Telemetry;

/// <summary>
/// The db.connect span: the time a payment waits for a pooled connection. During the incident nearly the
/// whole 15 s request is spent here, which is the evidence the investigation looks for (telemetry guide 2.3).
///
/// PaymentProcessor must stay identical to the golden fixture, so the span is measured from outside it:
/// it starts before ProcessPaymentAsync and ends when Npgsql starts the first command span (the connection
/// is in hand by then). It is a sibling of that command span, both children of the request, as in the fixture.
/// If the wait fails (pool exhausted), the caller ends it with an error.
/// </summary>
public sealed class PoolWaitSpan : IDisposable
{
    private static readonly AsyncLocal<StrongBox<Activity?>?> Pending = new();

    // One process-wide listener that closes the pending db.connect when Npgsql starts a command span.
    private static readonly ActivityListener CommandListener = CreateCommandListener();

    private readonly StrongBox<Activity?> _box;

    private PoolWaitSpan(StrongBox<Activity?> box) => _box = box;

    public static PoolWaitSpan Start()
    {
        _ = CommandListener;
        var parent = Activity.Current;
        var activity = PaymentsTelemetry.ActivitySource.StartActivity("db.connect", ActivityKind.Internal);
        activity?.SetTag("db.system", "postgresql");

        // Keep the request as the current span so the INSERT span is its child, not db.connect's.
        Activity.Current = parent;

        var box = new StrongBox<Activity?>(activity);
        Pending.Value = box;
        return new PoolWaitSpan(box);
    }

    /// <summary>Ends the wait as failed, when no connection was obtained.</summary>
    public void Fail(Exception exception)
    {
        var activity = Interlocked.Exchange(ref _box.Value, null);
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.AddException(exception);
        activity.Stop();
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _box.Value, null)?.Stop();
        Pending.Value = null;
    }

    private static ActivityListener CreateCommandListener()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            // Observe only; sampling stays with the OpenTelemetry tracer provider.
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
            ActivityStarted = static started =>
            {
                // Physical connection opens (CONNECT spans) are part of the wait, not its end.
                if (started.DisplayName.StartsWith("CONNECT", StringComparison.Ordinal))
                {
                    return;
                }

                var box = Pending.Value;
                if (box is not null && Interlocked.Exchange(ref box.Value, null) is { } wait)
                {
                    // The wait ends exactly where the command begins.
                    wait.SetEndTime(started.StartTimeUtc);
                    wait.Stop();
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
