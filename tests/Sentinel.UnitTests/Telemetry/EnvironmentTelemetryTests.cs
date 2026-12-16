using Microsoft.Extensions.Logging.Abstractions;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.UnitTests.Telemetry;

/// <summary>PL-22: a deployment is judged on the metrics of its own environment.</summary>
[Trait("Category", "Unit")]
[Trait("Id", "PL-22")]
public sealed class EnvironmentTelemetryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 14, 40, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("staging", VerificationResultKind.Failed)]
    [InlineData("production", VerificationResultKind.Passed)]
    public async Task Verify_OnlyStagingBroken_VerdictFollowsTheDeploymentsEnvironment(string environment, VerificationResultKind expected)
    {
        var deployment = new DeploymentFacts(Guid.NewGuid(), Guid.NewGuid(), "payments-api", environment, "1.4.3", DeploymentType.Fix, Now.AddMinutes(-10));
        var sut = new DeploymentVerifier(new StagingBroken(), new OneDeployment(deployment), new FixedClock(), NullLogger<DeploymentVerifier>.Instance);

        var verdict = await sut.VerifyAsync(deployment.Id, TestContext.Current.CancellationToken);

        verdict.Result.ShouldBe(expected, verdict.Reason);
        (verdict.Post["requests"] % 1).ShouldBe(0); // whole requests, although Prometheus extrapolates
    }

    private sealed class StagingBroken : ITelemetryQuery, IEnvironmentTelemetryQuery
    {
        public Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, string? environment, CancellationToken ct)
        {
            var value = metric switch
            {
                MetricNames.ErrorRate => environment == "staging" ? 0.4 : 0.001,
                MetricNames.RequestCount => 600.4,
                _ => 20,
            };
            return Task.FromResult<IReadOnlyList<MetricPoint>>([new MetricPoint(from, value, new Dictionary<string, string>())]);
        }

        public Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            throw new InvalidOperationException("The environment was not passed on.");

        public Task<IReadOnlyList<LogRecord>> SearchLogsAsync(string service, string? text, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<LogRecord>>([]);

        public Task<IReadOnlyList<TraceSummary>> GetSlowTracesAsync(string service, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TraceSummary>>([]);
    }

    private sealed class OneDeployment(DeploymentFacts deployment) : IDeploymentCatalog
    {
        public Task<DeploymentFacts?> GetAsync(Guid deploymentId, CancellationToken ct) => Task.FromResult<DeploymentFacts?>(deployment);

        public Task<DeploymentFacts?> FindLatestForIncidentAsync(Guid incidentId, string environment, CancellationToken ct) => Task.FromResult<DeploymentFacts?>(deployment);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }
}
