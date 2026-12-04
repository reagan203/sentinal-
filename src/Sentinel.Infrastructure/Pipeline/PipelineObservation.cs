using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sentinel.Domain;

namespace Sentinel.Infrastructure.Pipeline;

/// <summary>Sentinel:Pipeline. Webhook processing and the polling fallback (PL-15, deep-end O6/O7).</summary>
public sealed class PipelineOptions
{
    public const string SectionName = "Sentinel:Pipeline";

    /// <summary>Workflows Sentinel tracks; events for any other workflow are stored and ignored.</summary>
    public string[] Workflows { get; set; } = ["payments-ci", "payments-cd", "payments-rollback"];

    /// <summary>Poll GitHub every <see cref="PollInterval"/> while a tracked run is not completed (O7).</summary>
    public bool PollingEnabled { get; set; } = true;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Runs older than this are no longer polled, even if GitHub never reported completion.</summary>
    public TimeSpan PollGiveUpAfter { get; set; } = TimeSpan.FromHours(2);

    /// <summary>Fix branches are named {prefix}{incident key}, e.g. sentinel/fix-INC-1042.</summary>
    public string FixBranchPrefix { get; set; } = "sentinel/fix-";
}

/// <summary>Job kinds owned by the pipeline integration (PL-15).</summary>
public static class PipelineJobKinds
{
    /// <summary>Processes one stored webhook delivery.</summary>
    public const string WebhookProcess = "webhook.process";

    /// <summary>Polling fallback: refreshes runs that are not completed.</summary>
    public const string PipelinePoll = "pipeline.poll";
}

/// <summary>
/// One fact about a workflow run or job, from a webhook or from polling. Both paths produce these and feed the same
/// <see cref="PipelineEventProcessor"/>, so they converge and dedupe.
/// </summary>
/// <param name="DeliveryId">X-GitHub-Delivery, or "poll:{runId}:{job}:{status}".</param>
/// <param name="RunId">GitHub run id (0 for pull_request facts).</param>
/// <param name="Workflow">Workflow name, e.g. payments-cd.</param>
/// <param name="Job">Job name, or null for the workflow-level row.</param>
/// <param name="Status">Status.</param>
/// <param name="Conclusion">Conclusion (ActionRequired while a job waits for a reviewer).</param>
/// <param name="Url">html_url.</param>
/// <param name="HeadBranch">Head branch.</param>
/// <param name="HeadSha">Head commit sha.</param>
/// <param name="OccurredAt">When GitHub reported it.</param>
public sealed record PipelineObservation(
    string DeliveryId,
    long RunId,
    string Workflow,
    string? Job,
    PipelineRunStatus Status,
    PipelineConclusion? Conclusion,
    string Url,
    string? HeadBranch,
    string? HeadSha,
    DateTimeOffset OccurredAt);

/// <summary>A merged fix PR (pull_request closed + merged on a sentinel/fix-* branch).</summary>
public sealed record PullRequestMerged(string DeliveryId, int Number, string Url, string HeadBranch, string MergeCommitSha, DateTimeOffset OccurredAt);

/// <summary>Parses the three GitHub events Sentinel uses. Unknown events and malformed payloads yield nothing.</summary>
public static class GitHubPayloadParser
{
    public static IReadOnlyList<PipelineObservation> ParseRun(string deliveryId, string evt, JsonElement root, DateTimeOffset receivedAt)
    {
        switch (evt)
        {
            case "workflow_run" when root.TryGetProperty("workflow_run", out var run):
                return
                [
                    new PipelineObservation(deliveryId, Long(run, "id"), Str(run, "name") ?? "", null,
                        MapStatus(Str(run, "status")), MapConclusion(Str(run, "conclusion")), Str(run, "html_url") ?? "",
                        Str(run, "head_branch"), Str(run, "head_sha"), Time(run, "updated_at") ?? receivedAt),
                ];
            case "workflow_job" when root.TryGetProperty("workflow_job", out var job):
                var status = Str(job, "status");
                return
                [
                    new PipelineObservation(deliveryId, Long(job, "run_id"), Str(job, "workflow_name") ?? "", Str(job, "name"),
                        MapStatus(status),
                        status == "waiting" ? PipelineConclusion.ActionRequired : MapConclusion(Str(job, "conclusion")),
                        Str(job, "html_url") ?? "", Str(job, "head_branch"), Str(job, "head_sha"),
                        Time(job, "completed_at") ?? Time(job, "started_at") ?? receivedAt),
                ];
            default:
                return [];
        }
    }

    public static PullRequestMerged? ParseMerged(string deliveryId, string evt, JsonElement root, string fixBranchPrefix, DateTimeOffset receivedAt)
    {
        if (evt != "pull_request" || Str(root, "action") != "closed" || !root.TryGetProperty("pull_request", out var pr)
            || !pr.TryGetProperty("merged", out var merged) || merged.ValueKind != JsonValueKind.True)
        {
            return null;
        }

        var head = pr.TryGetProperty("head", out var h) ? Str(h, "ref") : null;
        var sha = Str(pr, "merge_commit_sha");
        if (head is null || sha is null || !head.StartsWith(fixBranchPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        return new PullRequestMerged(deliveryId, pr.TryGetProperty("number", out var n) && n.TryGetInt32(out var num) ? num : 0,
            Str(pr, "html_url") ?? "", head, sha, Time(pr, "merged_at") ?? receivedAt);
    }

    /// <summary>GitHub status → ours. requested, queued, waiting and pending are all "not started yet".</summary>
    public static PipelineRunStatus MapStatus(string? status) => status switch
    {
        "in_progress" => PipelineRunStatus.InProgress,
        "completed" => PipelineRunStatus.Completed,
        _ => PipelineRunStatus.Queued,
    };

    public static PipelineConclusion? MapConclusion(string? conclusion) => conclusion switch
    {
        "success" => PipelineConclusion.Success,
        "failure" => PipelineConclusion.Failure,
        "cancelled" => PipelineConclusion.Cancelled,
        "skipped" => PipelineConclusion.Skipped,
        "timed_out" => PipelineConclusion.TimedOut,
        "action_required" => PipelineConclusion.ActionRequired,
        "neutral" => PipelineConclusion.Neutral,
        "stale" => PipelineConclusion.Stale,
        _ => null,
    };

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt64(out var l) ? l : 0;

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
}

/// <summary>X-Hub-Signature-256 check (FR-15, NFR-S2).</summary>
public static class GitHubWebhookSignature
{
    public const string Prefix = "sha256=";

    /// <summary>True only when <paramref name="header"/> is "sha256=&lt;hex&gt;" of HMAC-SHA256(secret, body). Constant time.</summary>
    public static bool IsValid(string? secret, ReadOnlySpan<byte> body, string? header)
    {
        if (string.IsNullOrEmpty(secret) || header is null || !header.StartsWith(Prefix, StringComparison.Ordinal)
            || header.Length != Prefix.Length + 64)
        {
            return false;
        }

        byte[] given;
        try
        {
            given = Convert.FromHexString(header.AsSpan(Prefix.Length));
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>For tests and tools: the header value GitHub would send.</summary>
    public static string Sign(string secret, ReadOnlySpan<byte> body) =>
        Prefix + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
}
