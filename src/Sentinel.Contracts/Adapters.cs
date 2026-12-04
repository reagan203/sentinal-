namespace Sentinel.Contracts;

/// <summary>Which implementation of a contract to register (SRS 13.3 swap protocol).</summary>
public enum AdapterMode
{
    /// <summary>The fixture or in-memory fake shipped at C0.</summary>
    Fake,
    /// <summary>The real implementation; must pass the same contract tests as the fake.</summary>
    Real,
}

/// <summary>Adapter switches bound from configuration section <see cref="SectionName"/>.</summary>
public sealed class SentinelAdapterOptions
{
    /// <summary>Configuration section: Sentinel:Adapters.</summary>
    public const string SectionName = "Sentinel:Adapters";

    /// <summary>ITelemetryQuery (real: PL-08).</summary>
    public AdapterMode Telemetry { get; set; } = AdapterMode.Fake;
    /// <summary>IRepositoryReader (real: PL-11).</summary>
    public AdapterMode Repository { get; set; } = AdapterMode.Fake;
    /// <summary>IPatchWorkspace (real: PL-17).</summary>
    public AdapterMode Workspace { get; set; } = AdapterMode.Fake;
    /// <summary>ISandboxRunner (real: PL-17).</summary>
    public AdapterMode Sandbox { get; set; } = AdapterMode.Fake;
    /// <summary>IPipelineGateway (real: PL-14).</summary>
    public AdapterMode Pipeline { get; set; } = AdapterMode.Fake;
    /// <summary>IIncidentStore (real: PL-04).</summary>
    public AdapterMode Store { get; set; } = AdapterMode.Fake;
    /// <summary>IEventPublisher (real: PL-09).</summary>
    public AdapterMode Events { get; set; } = AdapterMode.Fake;
    /// <summary>ILlmProvider (real: AI-01, Dev 2).</summary>
    public AdapterMode Llm { get; set; } = AdapterMode.Fake;
    /// <summary>IOrchestrator (real: AI-02, Dev 2).</summary>
    public AdapterMode Orchestrator { get; set; } = AdapterMode.Fake;
    /// <summary>IDeploymentVerifier (real: AI-12, Dev 2).</summary>
    public AdapterMode Verifier { get; set; } = AdapterMode.Fake;
}
