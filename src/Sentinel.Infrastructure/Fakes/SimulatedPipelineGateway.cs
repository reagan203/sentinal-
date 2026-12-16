using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Fakes;

/// <summary>Options for <see cref="SimulatedPipelineGateway"/>.</summary>
public sealed class SimulatedPipelineOptions
{
    public const string SectionName = "Sentinel:Fakes:Pipeline";

    /// <summary>Where the simulated links point.</summary>
    public string WebBaseUrl { get; set; } = "https://github.com";
    public string Owner { get; set; } = "acme";
    public string Repo { get; set; } = "sentinel-demo";
    public TimeSpan QueuedFor { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan RunningFor { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Fake mode merges a fix PR as soon as its CI passes (on the real repo a person merges it).</summary>
    public bool AutoMerge { get; set; } = true;

    /// <summary>How long the production job waits for its reviewer before the simulation approves it.</summary>
    public TimeSpan ProductionApprovalAfter { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How often the simulated verify-staging gate asks the verifier again while it is Pending.</summary>
    public TimeSpan GatePollEvery { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The gate gives up (CD fails) when staging is still not verified after this long.</summary>
    public TimeSpan GateTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>"staging" or "production": the first deployment of every fix to it fails. Empty: nothing fails.</summary>
    public string FailDeploymentTo { get; set; } = string.Empty;

    /// <summary>After a simulated failure, a person re-runs the job this much later. Zero: nobody does.</summary>
    public TimeSpan RerunAfter { get; set; } = TimeSpan.Zero;

    /// <summary>A dispatched rollback takes this long.</summary>
    public TimeSpan RollbackTakes { get; set; } = TimeSpan.FromSeconds(10);

    public string PullRequestUrl(int number) => $"{RepositoryUrl}/pull/{number}";

    public string RunUrl(long runId) => $"{RepositoryUrl}/actions/runs/{runId}";

    private string RepositoryUrl => $"{WebBaseUrl.TrimEnd('/')}/{Owner}/{Repo}";
}

/// <summary>
/// Simulated GitHub: PRs start at #57 and are idempotent per branch; every run walks
/// Queued -> InProgress -> Completed(Success) on timed stages measured with IClock. Run ids start at the clock's Unix
/// milliseconds: PipelineRuns and Deployments are keyed by run id and outlive this process, so a fixed start would
/// reuse stored ids after a restart and every event of the new runs would be dropped as already seen. With an
/// <see cref="IPipelineSimulation"/> (the worker), a new PR or dispatch also starts the simulated delivery.
/// </summary>
public sealed class SimulatedPipelineGateway(IClock clock, IOptions<SimulatedPipelineOptions> options, IPipelineSimulation? simulation = null)
    : IPipelineGateway
{
    private readonly ConcurrentDictionary<string, PullRequestInfo> _prs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, (string Workflow, DateTimeOffset StartedAt)> _runs = new();
    private readonly ConcurrentDictionary<string, long> _dispatches = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private int _nextPr = 57;
    private long _nextRun = clock.UtcNow.ToUnixTimeMilliseconds();

    public IReadOnlyList<(string Workflow, IReadOnlyDictionary<string, string> Inputs)> Dispatched => _dispatched.ToList();
    private readonly ConcurrentQueue<(string, IReadOnlyDictionary<string, string>)> _dispatched = new();

    public async Task<PullRequestInfo> OpenPullRequestAsync(OpenPrRequest request, CancellationToken ct)
    {
        PullRequestInfo pr;
        long ciRun;
        lock (_gate)
        {
            if (_prs.TryGetValue(request.BranchName, out var existing))
            {
                return existing;
            }

            var o = options.Value;
            var number = _nextPr++;
            pr = new PullRequestInfo(number, o.PullRequestUrl(number), request.BranchName,
                SnapshotRepositoryReader.GitBlobSha(request.BranchName + request.UnifiedDiff));
            _prs[request.BranchName] = pr;
            ciRun = _nextRun++;
            _runs[ciRun] = ("ci.yml", clock.UtcNow);
        }

        if (simulation is not null)
        {
            await simulation.PullRequestOpenedAsync(pr, request.IncidentKey, ciRun, ct);
        }

        return pr;
    }

    public async Task DispatchWorkflowAsync(string? repository, string workflow, IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        var key = inputs.TryGetValue("idempotency_key", out var k) ? $"{workflow}:{k}" : $"{workflow}:{Guid.NewGuid():N}";
        long id;
        lock (_gate)
        {
            if (_dispatches.ContainsKey(key))
            {
                return;
            }

            id = _nextRun++;
            _dispatches[key] = id;
            _runs[id] = (workflow, clock.UtcNow);
            _dispatched.Enqueue((workflow, inputs));
        }

        if (simulation is not null)
        {
            await simulation.WorkflowDispatchedAsync(workflow, inputs, id, ct);
        }
    }

    /// <summary>A new run id for a workflow the simulation starts itself (the CD run after a merge).</summary>
    public long StartRun(string workflow)
    {
        lock (_gate)
        {
            var id = _nextRun++;
            _runs[id] = (workflow, clock.UtcNow);
            return id;
        }
    }

    /// <summary>Run ids created so far (PR CI runs and dispatched workflows).</summary>
    public IReadOnlyCollection<long> RunIds => _runs.Keys.ToList();

    public Task<PipelineRunInfo> GetRunAsync(string? repository, long runId, CancellationToken ct)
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
        var url = o.RunUrl(runId);
        var jobs = new[] { "build", "test" }
            .Select(j => new PipelineJobInfo(j, status, conclusion, url))
            .ToList();
        return Task.FromResult(new PipelineRunInfo(runId, run.Workflow, status, conclusion, url, jobs));
    }
}
