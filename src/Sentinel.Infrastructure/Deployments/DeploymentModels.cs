using System.Text.Json.Serialization;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Deployments;

/// <summary>Job kinds owned by the deployments integration (PL-16).</summary>
public static class DeploymentJobKinds
{
    /// <summary>Hands a recorded deployment to IOrchestrator.OnDeploymentAsync in the worker.</summary>
    public const string Recorded = "deployment.recorded";
}

/// <summary>
/// Sentinel:FakeVerifier. Drives the simulated verifier used while Sentinel:Adapters:Verifier = Fake (until Dev 2's
/// AI-12 lands): Pending for <see cref="PendingSeconds"/> after the deployment was reported, then <see cref="Result"/>.
/// </summary>
public sealed class FakeVerifierOptions
{
    public const string SectionName = "Sentinel:FakeVerifier";

    /// <summary>The verdict once the window has elapsed: Passed, Failed or Inconclusive.</summary>
    public VerificationResultKind Result { get; set; } = VerificationResultKind.Passed;

    /// <summary>Seconds the verdict stays Pending. 20 keeps the demo pipeline short; the real window is 60 s (S8).</summary>
    public int PendingSeconds { get; set; } = 20;
}

/// <summary>POST /api/v1/deployments body (SRS 10.4, contracts/openapi.yaml DeploymentReport).</summary>
public sealed record DeploymentReport(
    string? ServiceId,
    string? Environment,
    string? Version,
    string? CommitSha,
    string? ImageTag,
    DeploymentType? Type,
    long? PipelineRunId,
    Guid? RemediationId);

/// <summary>201 body: the id and where the gate polls.</summary>
public sealed record DeploymentCreatedDto(Guid Id, string VerificationUrl);

/// <summary>contracts/openapi.yaml Deployment.</summary>
public sealed record DeploymentDto(Guid Id, Guid ServiceId, Guid EnvironmentId, string Environment, string Version, string CommitSha,
    string ImageTag, DeploymentType Type, DeploymentStatus Status, string TriggeredBy, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>contracts/openapi.yaml GoldenSignals.</summary>
public sealed record GoldenSignalsDto(
    double ErrorRate,
    double P95Ms,
    double PoolPct,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Requests)
{
    public static GoldenSignalsDto From(IReadOnlyDictionary<string, double> values) => new(
        values.GetValueOrDefault("errorRate"), values.GetValueOrDefault("p95Ms"), values.GetValueOrDefault("poolPct"),
        values.TryGetValue("requests", out var r) ? (long)r : null);
}

/// <summary>contracts/openapi.yaml Verification: what sentinel-gate.sh polls.</summary>
public sealed record VerificationDto(Guid DeploymentId, VerificationResultKind Result, GoldenSignalsDto Baseline, GoldenSignalsDto Post,
    string Reason, DateTimeOffset CheckedAt);

/// <summary>Result of recording a deployment: <see cref="Created"/> is false for an idempotent repeat.</summary>
public sealed record RecordedDeployment(DeploymentDto Deployment, bool Created, Guid? IncidentId);
