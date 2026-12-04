namespace Sentinel.Infrastructure.Jobs;

/// <summary>Job queue and worker settings (Sentinel:Jobs). Tests shrink the lease and heartbeat.</summary>
public sealed class JobOptions
{
    public const string SectionName = "Sentinel:Jobs";

    /// <summary>Concurrent jobs per worker process.</summary>
    public int Slots { get; set; } = 2;

    /// <summary>How long a claim is valid without a heartbeat (database clock).</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How often a running job extends its lease. Must be well under <see cref="LeaseDuration"/>.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Idle poll interval.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Attempts before a job is Dead.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Retry delay after the first failure; doubles each attempt.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>On shutdown, how long running jobs may finish before their leases are released.</summary>
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Owner name written to LeaseOwner. Empty = machine:pid:random.</summary>
    public string? WorkerId { get; set; }
}
