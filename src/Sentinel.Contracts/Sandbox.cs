using Sentinel.Domain;

namespace Sentinel.Contracts;

/// <summary>Builds and tests a patch in an isolated container (PL-17). Fake: ScriptedSandboxRunner.</summary>
/// <remarks>CT-06: always returns outcome, logs and duration; failing tests are a result, never an exception.</remarks>
public interface ISandboxRunner
{
    /// <summary>Runs the fixed build-and-test script for a patch.</summary>
    /// <param name="request">What to run.</param>
    /// <param name="ct">Cancellation token. Cancellation throws <see cref="OperationCanceledException"/>.</param>
    Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken ct);
}

/// <summary>A sandbox request.</summary>
/// <param name="RepositoryId">Repositories.Id as a string.</param>
/// <param name="BaseSha">Commit the diff applies to.</param>
/// <param name="UnifiedDiff">The patch.</param>
/// <param name="TestFilter">Optional dotnet test filter.</param>
/// <param name="Timeout">Hard timeout (default 180 s, NFR-S4).</param>
/// <param name="Project">The service's code and sandbox image, from its stored settings. Without it nothing runs.</param>
public sealed record SandboxRequest(string RepositoryId, string BaseSha, string UnifiedDiff, string? TestFilter, TimeSpan Timeout, CodeProject? Project = null);

/// <summary>A sandbox result.</summary>
/// <param name="Outcome">Passed, Failed or Inconclusive (timeout or infrastructure error).</param>
/// <param name="Passed">Passed test count.</param>
/// <param name="Failed">Failed test count.</param>
/// <param name="Skipped">Skipped test count.</param>
/// <param name="FailedTests">Fully qualified names of failing tests.</param>
/// <param name="Logs">Redacted build and test output.</param>
/// <param name="DurationMs">Wall-clock duration.</param>
public sealed record SandboxResult(
    ValidationOutcome Outcome,
    int Passed,
    int Failed,
    int Skipped,
    IReadOnlyList<string> FailedTests,
    string Logs,
    long DurationMs);
