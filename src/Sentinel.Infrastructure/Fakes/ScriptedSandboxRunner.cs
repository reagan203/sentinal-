using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>Options for <see cref="ScriptedSandboxRunner"/>.</summary>
public sealed class ScriptedSandboxOptions
{
    public const string SectionName = "Sentinel:Fakes:Sandbox";

    /// <summary>Simulated run time.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>Pass/fail by fixture rule: a diff containing "await using var conn" passes; anything else fails one test.</summary>
public sealed class ScriptedSandboxRunner(IOptions<ScriptedSandboxOptions> options) : ISandboxRunner
{
    public const string RegressionTest = "PaymentsApi.Tests.PaymentProcessorTests.ProcessPayment_200Payments_PoolReturnsToZero";

    public async Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        if (options.Value.Delay > TimeSpan.Zero)
        {
            await Task.Delay(options.Value.Delay, ct);
        }

        var passes = request.UnifiedDiff.Contains("await using var conn", StringComparison.Ordinal);
        return passes
            ? new SandboxResult(ValidationOutcome.Passed, 48, 0, 0, [],
                "[simulated] dotnet build: 0 warnings, 0 errors\n[simulated] dotnet test: Passed 48, Failed 0, Skipped 0", sw.ElapsedMilliseconds)
            : new SandboxResult(ValidationOutcome.Failed, 47, 1, 0, [RegressionTest],
                $"[simulated] dotnet build: 0 warnings, 0 errors\n[simulated] Failed {RegressionTest}: pool in-use 100 after 200 payments, expected 0\n[simulated] dotnet test: Passed 47, Failed 1, Skipped 0",
                sw.ElapsedMilliseconds);
    }
}
