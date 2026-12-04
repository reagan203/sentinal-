using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>Options for <see cref="SimulatedPipelineGateway"/>.</summary>
public sealed class SimulatedPipelineOptions
{
    public const string SectionName = "Sentinel:Fakes:Pipeline";

    public string Owner { get; set; } = "acme";
    public string Repo { get; set; } = "sentinel-demo";
    public TimeSpan QueuedFor { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan RunningFor { get; set; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Simulated GitHub: PRs start at #57 and are idempotent per branch; every run walks
/// Queued -> InProgress -> Completed(Success) on timed stages measured with IClock.
/// </summary>
public sealed class SimulatedPipelineGateway(IClock clock, IOptions<SimulatedPipelineOptions> options) : IPipelineGateway
{
    private readonly ConcurrentDictionary<string, PullRequestInfo> _prs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, (string Workflow, DateTimeOffset StartedAt)> _runs = new();
    private readonly ConcurrentDictionary<string, long> _dispatches = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private int _nextPr = 57;
    private long _nextRun = 1188233;

    public IReadOnlyList<(string Workflow, IReadOnlyDictionary<string, string> Inputs)> Dispatched => _dispatched.ToList();
    private readonly ConcurrentQueue<(string, IReadOnlyDictionary<string, string>)> _dispatched = new();

    public Task<PullRequestInfo> OpenPullRequestAsync(OpenPrRequest request, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_prs.TryGetValue(request.BranchName, out var existing))
            {
                return Task.FromResult(existing);
            }

            var o = options.Value;
            var number = _nextPr++;
            var pr = new PullRequestInfo(number, $"https://github.com/{o.Owner}/{o.Repo}/pull/{number}", request.BranchName,
                SnapshotRepositoryReader.GitBlobSha(request.BranchName + request.UnifiedDiff));
            _prs[request.BranchName] = pr;
            _runs[_nextRun++] = ("ci.yml", clock.UtcNow);
            return Task.FromResult(pr);
        }
    }

    public Task DispatchWorkflowAsync(string workflow, IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        var key = inputs.TryGetValue("idempotency_key", out var k) ? $"{workflow}:{k}" : $"{workflow}:{Guid.NewGuid():N}";
        lock (_gate)
        {
            if (_dispatches.ContainsKey(key))
            {
                return Task.CompletedTask;
            }

            var id = _nextRun++;
            _dispatches[key] = id;
            _runs[id] = (workflow, clock.UtcNow);
            _dispatched.Enqueue((workflow, inputs));
        }

        return Task.CompletedTask;
    }

    /// <summary>Run ids created so far (PR CI runs and dispatched workflows).</summary>
    public IReadOnlyCollection<long> RunIds => _runs.Keys.ToList();

    public Task<PipelineRunInfo> GetRunAsync(long runId, CancellationToken ct)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            throw new NotFoundException("PipelineRun", runId);
        }

        var o = options.Value;
        var elapsed = clock.UtcNow - run.StartedAt;
        var (status, conclusion) = elapsed < o.QueuedFor
            ? (PipelineRunStatus.Queued, (PipelineConclusion?)null)
            : elapsed < o.QueuedFor + o.RunningFor
                ? (PipelineRunStatus.InProgress, null)
                : (PipelineRunStatus.Completed, PipelineConclusion.Success);
        var url = $"https://github.com/{o.Owner}/{o.Repo}/actions/runs/{runId}";
        var jobs = new[] { "build", "test" }
            .Select(j => new PipelineJobInfo(j, status, conclusion, url))
            .ToList();
        return Task.FromResult(new PipelineRunInfo(runId, run.Workflow, status, conclusion, url, jobs));
    }
}
