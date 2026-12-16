using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Pipeline;

namespace Sentinel.Infrastructure.GitHub;

/// <summary>
/// The real IPipelineGateway (PL-14, FR-14, FR-15, FR-19) over the GitHub REST API. Every side effect is idempotent
/// (deep-end O1): progress is recorded in IdempotencyKeys after each step, so a retry or a second call repeats nothing
/// that already happened. The commit is built with the Git Data API (blobs, tree, commit, ref), so no local push or
/// credentials on disk are needed.
/// </summary>
public sealed partial class GitHubPipelineGateway(
    GitHubApiClient github,
    IPatchWorkspace workspaces,
    IdempotencyStore idempotency,
    IDbContextFactory<SentinelDbContext> contexts,
    IOptions<GitHubOptions> options,
    IClock clock,
    ILogger<GitHubPipelineGateway> logger) : IPipelineGateway
{
    /// <summary>The operation name of a stored pull request in IdempotencyKeys.</summary>
    public const string OpenPullRequestOperation = "OpenPullRequest";

    /// <summary>Hidden marker cd.yml reads to link a merged PR to its remediation (PL-12).</summary>
    public const string RemediationMarkerPrefix = "<!-- sentinel:remediation=";

    /// <summary>Between two looks for the run a dispatch started; <see cref="GitHubOptions.DispatchRunLookup"/> bounds them.</summary>
    private static readonly TimeSpan DispatchLookupInterval = TimeSpan.FromSeconds(2);

    public async Task<PullRequestInfo> OpenPullRequestAsync(OpenPrRequest request, CancellationToken ct)
    {
        if (!request.BranchName.StartsWith(FixBranches.Prefix, StringComparison.Ordinal) || request.BranchName.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Sentinel only writes branches named {FixBranches.Prefix}*; got '{request.BranchName}'.", nameof(request));
        }

        if (!request.Body.Contains(RemediationMarkerPrefix, StringComparison.Ordinal))
        {
            LogNoMarker(logger, request.IncidentKey);
        }

        var (owner, repo, baseBranch) = await ResolveRepositoryAsync(request.RepositoryId, ct);
        // One key per attempt: the same diff on the same base is the same attempt (the contract carries no attempt number).
        var key = $"pr:{request.IncidentKey}:{Hash(request.BaseSha + "\n" + request.UnifiedDiff)}";
        await using var scope = await idempotency.BeginAsync(key, OpenPullRequestOperation, ct);

        if (scope.GetInt64("number") is { } doneNumber)
        {
            return new PullRequestInfo((int)doneNumber, scope.GetString("url")!, scope.GetString("branch")!, scope.GetString("headSha")!);
        }

        var open = await FindOpenPullRequestAsync(owner, repo, request.BranchName, ct);
        var commitSha = scope.GetString("commitSha");
        if (commitSha is null)
        {
            commitSha = await CreateCommitAsync(owner, repo, request, ct);
            await scope.SetAsync(new Dictionary<string, object> { ["commitSha"] = commitSha }, ct);
        }

        if (open is not { } existing || existing.GetProperty("head").GetProperty("sha").GetString() != commitSha)
        {
            await PointBranchAsync(owner, repo, request.BranchName, commitSha, ct);
        }

        var pr = open ?? await CreatePullRequestAsync(owner, repo, baseBranch, request, ct);
        var number = pr.GetProperty("number").GetInt32();
        await AddLabelsAsync(owner, repo, number, request.Labels, ct);

        var info = new PullRequestInfo(number, pr.GetProperty("html_url").GetString()!, request.BranchName, commitSha);
        await scope.SetAsync(new Dictionary<string, object> { ["number"] = info.Number, ["url"] = info.Url, ["branch"] = info.Branch, ["headSha"] = info.HeadSha }, ct);
        LogOpened(logger, request.IncidentKey, number, open is null ? "opened" : "updated");
        return info;
    }

    public async Task DispatchWorkflowAsync(string? repository, string workflow, IReadOnlyDictionary<string, string> inputs, CancellationToken ct)
    {
        if (!inputs.TryGetValue("idempotency_key", out var idempotencyKey) || string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new ArgumentException("Workflow dispatches need inputs[\"idempotency_key\"] (deep-end O1).", nameof(inputs));
        }

        var (owner, repo, branch) = await ResolveRepositoryAsync(repository, ct);
        await using var scope = await idempotency.BeginAsync($"dispatch:{workflow}:{idempotencyKey}", "DispatchWorkflow", ct);
        if (scope.GetString("dispatchedAt") is null)
        {
            var since = clock.UtcNow.AddSeconds(-5);
            await github.PostAsync($"repos/{owner}/{repo}/actions/workflows/{Uri.EscapeDataString(workflow)}/dispatches",
                new { @ref = branch, inputs }, ct);
            await scope.SetAsync(new Dictionary<string, object> { ["dispatchedAt"] = since.ToString("O", CultureInfo.InvariantCulture) }, ct);
            LogDispatched(logger, workflow, idempotencyKey);
        }

        if (scope.GetInt64("runId") is null && await FindDispatchedRunAsync(owner, repo, workflow, idempotencyKey, scope.GetString("dispatchedAt")!, ct) is { } runId)
        {
            await scope.SetAsync(new Dictionary<string, object> { ["runId"] = runId }, ct);
        }
    }

    public async Task<PipelineRunInfo> GetRunAsync(string? repository, long runId, CancellationToken ct)
    {
        var (owner, repo, _) = await ResolveRepositoryAsync(repository, ct);
        var run = await github.TryGetAsync($"repos/{owner}/{repo}/actions/runs/{runId}", ct) ?? throw new NotFoundException("PipelineRun", runId);
        var jobs = await github.GetAsync($"repos/{owner}/{repo}/actions/runs/{runId}/jobs?per_page=100", ct);

        var list = new List<PipelineJobInfo>();
        foreach (var job in jobs.TryGetProperty("jobs", out var array) ? array.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            var status = Str(job, "status");
            list.Add(new PipelineJobInfo(Str(job, "name") ?? "", GitHubPayloadParser.MapStatus(status),
                // A job waiting for a required reviewer: the UI shows "Waiting for approval in GitHub" (UI-T28).
                status == "waiting" ? PipelineConclusion.ActionRequired : GitHubPayloadParser.MapConclusion(Str(job, "conclusion")),
                Str(job, "html_url")));
        }

        var runStatus = Str(run, "status");
        return new PipelineRunInfo(runId, Str(run, "name") ?? "", GitHubPayloadParser.MapStatus(runStatus),
            runStatus == "waiting" ? PipelineConclusion.ActionRequired : GitHubPayloadParser.MapConclusion(Str(run, "conclusion")),
            Str(run, "html_url") ?? "", list, run.TryGetProperty("run_attempt", out var attempt) && attempt.TryGetInt32(out var n) && n > 0 ? n : 1);
    }

    private async Task<string> CreateCommitAsync(string owner, string repo, OpenPrRequest request, CancellationToken ct)
    {
        var changes = UnifiedDiffPaths.Parse(request.UnifiedDiff);
        if (changes.Count == 0)
        {
            throw new InvalidOperationException("The diff changes no files.");
        }

        // Full new file contents come from a workspace with the patch applied (PL-17 rules: DiffPolicy, git apply --check).
        await using var workspace = await workspaces.CreateAsync(request.RepositoryId, request.BaseSha, request.UnifiedDiff, request.Project?.AllowedRoots ?? [], ct);
        var baseCommit = await github.GetAsync($"repos/{owner}/{repo}/git/commits/{request.BaseSha}", ct);
        var baseTree = baseCommit.GetProperty("tree").GetProperty("sha").GetString()!;

        var tree = new List<object>();
        foreach (var change in changes)
        {
            if (change.Deleted)
            {
                tree.Add(new Dictionary<string, object?> { ["path"] = change.Path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = null });
                continue;
            }

            var bytes = await File.ReadAllBytesAsync(Path.Combine(workspace.Path, change.Path.Replace('/', Path.DirectorySeparatorChar)), ct);
            var blob = await github.PostAsync($"repos/{owner}/{repo}/git/blobs", new { content = Convert.ToBase64String(bytes), encoding = "base64" }, ct);
            tree.Add(new Dictionary<string, object?> { ["path"] = change.Path, ["mode"] = "100644", ["type"] = "blob", ["sha"] = blob.GetProperty("sha").GetString() });
        }

        var newTree = await github.PostAsync($"repos/{owner}/{repo}/git/trees", new { base_tree = baseTree, tree }, ct);
        var commit = await github.PostAsync($"repos/{owner}/{repo}/git/commits", new
        {
            message = $"{request.IncidentKey}: {request.Title}",
            tree = newTree.GetProperty("sha").GetString(),
            parents = new[] { request.BaseSha },
        }, ct);
        return commit.GetProperty("sha").GetString()!;
    }

    private async Task PointBranchAsync(string owner, string repo, string branch, string sha, CancellationToken ct)
    {
        if (!branch.StartsWith(FixBranches.Prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Refusing to write ref {branch}: only {FixBranches.Prefix}* may be created or force-updated.");
        }

        var refPath = $"repos/{owner}/{repo}/git/refs/heads/{EscapePath(branch)}";
        if (await github.TryGetAsync($"repos/{owner}/{repo}/git/ref/heads/{EscapePath(branch)}", ct) is null)
        {
            await github.PostAsync($"repos/{owner}/{repo}/git/refs", new { @ref = $"refs/heads/{branch}", sha }, ct);
        }
        else
        {
            await github.PatchAsync(refPath, new { sha, force = true }, ct); // a retry attempt replaces the previous fix commit
        }
    }

    private async Task<JsonElement?> FindOpenPullRequestAsync(string owner, string repo, string branch, CancellationToken ct)
    {
        var list = await github.GetAsync($"repos/{owner}/{repo}/pulls?state=open&head={Uri.EscapeDataString($"{owner}:{branch}")}", ct);
        return list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? list[0] : null;
    }

    private async Task<JsonElement> CreatePullRequestAsync(string owner, string repo, string baseBranch, OpenPrRequest request, CancellationToken ct)
    {
        try
        {
            return await github.PostAsync($"repos/{owner}/{repo}/pulls",
                new { title = request.Title, head = request.BranchName, @base = baseBranch, body = request.Body, maintainer_can_modify = false }, ct);
        }
        catch (GitHubApiException ex) when (ex.Status == System.Net.HttpStatusCode.UnprocessableEntity)
        {
            // "A pull request already exists": another attempt opened it between our lookup and the create.
            if (await FindOpenPullRequestAsync(owner, repo, request.BranchName, ct) is { } raced)
            {
                return raced;
            }

            throw;
        }
    }

    private async Task AddLabelsAsync(string owner, string repo, int number, IReadOnlyList<string> labels, CancellationToken ct)
    {
        foreach (var label in labels.Where(l => l.StartsWith("incident:", StringComparison.Ordinal)))
        {
            try
            {
                await github.PostAsync($"repos/{owner}/{repo}/labels", new { name = label, color = "d93f0b", description = "Sentinel incident" }, ct);
            }
            catch (GitHubApiException ex) when (ex.Status == System.Net.HttpStatusCode.UnprocessableEntity)
            {
                // already exists
            }
        }

        await github.PostAsync($"repos/{owner}/{repo}/issues/{number}/labels", new { labels }, ct);
    }

    private async Task<long?> FindDispatchedRunAsync(string owner, string repo, string workflow, string idempotencyKey, string dispatchedAt, CancellationToken ct)
    {
        // GitHub answers the dispatch with 204 and no run id. rollback.yml's run-name carries the idempotency key, so
        // the run is matched exactly. The run can take a few seconds to appear; the PL-15 poller links it otherwise.
        var since = DateTimeOffset.Parse(dispatchedAt, CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var deadline = clock.UtcNow + options.Value.DispatchRunLookup;
        while (true)
        {
            var runs = await github.GetAsync(
                $"repos/{owner}/{repo}/actions/workflows/{Uri.EscapeDataString(workflow)}/runs?event=workflow_dispatch&created={Uri.EscapeDataString(">=" + since)}&per_page=20", ct);
            foreach (var run in runs.TryGetProperty("workflow_runs", out var array) ? array.EnumerateArray() : Enumerable.Empty<JsonElement>())
            {
                var name = Str(run, "display_title") ?? Str(run, "name") ?? "";
                if (name.Contains(idempotencyKey, StringComparison.Ordinal))
                {
                    return run.GetProperty("id").GetInt64();
                }
            }

            if (clock.UtcNow >= deadline)
            {
                LogRunNotFound(logger, workflow, idempotencyKey);
                return null;
            }

            await Task.Delay(DispatchLookupInterval, ct); // a short, bounded wait inside one call; not a timer
        }
    }

    /// <summary>A connected repository by id, "owner/name", or the configured one, with the branch fixes go to.</summary>
    private async Task<(string Owner, string Repo, string Branch)> ResolveRepositoryAsync(string? repository, CancellationToken ct)
    {
        if (Guid.TryParse(repository, out var id))
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.Repositories.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Owner, r.Name, r.DefaultBranch }).FirstOrDefaultAsync(ct);
            if (row is not null && row.Owner.Length > 0 && row.Name.Length > 0)
            {
                return (row.Owner, row.Name, string.IsNullOrWhiteSpace(row.DefaultBranch) ? options.Value.BaseBranch : row.DefaultBranch);
            }
        }

        var (owner, name) = ParseRepository(repository?.Contains('/', StringComparison.Ordinal) == true ? repository : options.Value.Repository);
        return (owner, name, options.Value.BaseBranch);
    }

    private static (string Owner, string Repo) ParseRepository(string value)
    {
        var parts = value.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2
            ? (parts[0], parts[1])
            : throw new InvalidOperationException("Set SENTINEL_GITHUB_REPOSITORY (owner/name) for the real pipeline gateway.");
    }

    private static string EscapePath(string branch) => string.Join('/', branch.Split('/').Select(Uri.EscapeDataString));

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "PR body for {IncidentKey} has no sentinel:remediation marker; cd.yml cannot link the merge to the remediation")]
    private static partial void LogNoMarker(ILogger logger, string incidentKey);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fix PR for {IncidentKey}: #{Number} {Action}")]
    private static partial void LogOpened(ILogger logger, string incidentKey, int number, string action);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dispatched {Workflow} with idempotency key {Key}")]
    private static partial void LogDispatched(ILogger logger, string workflow, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dispatched {Workflow} ({Key}) but its run did not appear yet; the pipeline poller links it later")]
    private static partial void LogRunNotFound(ILogger logger, string workflow, string key);
}

/// <summary>Files a unified diff touches. Renames count as delete old + write new.</summary>
public static class UnifiedDiffPaths
{
    public sealed record Change(string Path, bool Deleted);

    public static IReadOnlyList<Change> Parse(string diff)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        string? oldPath = null;
        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                oldPath = null;
            }
            else if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                oldPath = StripPrefix(line[4..], "a/");
            }
            else if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var newPath = StripPrefix(line[4..], "b/");
                if (newPath is null && oldPath is not null)
                {
                    result[oldPath] = true;
                }
                else if (newPath is not null)
                {
                    if (oldPath is not null && oldPath != newPath)
                    {
                        result[oldPath] = true;
                    }

                    result[newPath] = false;
                }
            }
            else if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                result[line["rename from ".Length..]] = true;
            }
            else if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                result[line["rename to ".Length..]] = false;
            }
        }

        return result.Select(kv => new Change(kv.Key, kv.Value)).ToList();
    }

    private static string? StripPrefix(string path, string prefix)
    {
        var p = path.Split('\t')[0].Trim();
        if (p == "/dev/null")
        {
            return null;
        }

        return p.StartsWith(prefix, StringComparison.Ordinal) ? p[prefix.Length..] : p;
    }
}
