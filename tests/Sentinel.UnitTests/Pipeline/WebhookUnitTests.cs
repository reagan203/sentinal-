using System.Text;
using System.Text.Json;
using Sentinel.Domain;
using Sentinel.Infrastructure.Pipeline;

namespace Sentinel.UnitTests.Pipeline;

[Trait("Category", "Unit")]
public sealed class WebhookUnitTests
{
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"zen":"Keep it logically awesome."}""");

    [Fact]
    [Trait("Id", "PL-T35")]
    public void IsValid_SignatureFromSameSecret_True() =>
        GitHubWebhookSignature.IsValid("s3cret", Body, GitHubWebhookSignature.Sign("s3cret", Body)).ShouldBeTrue();

    [Theory]
    [Trait("Id", "PL-T35")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha1=abc")]
    [InlineData("sha256=nothex")]
    [InlineData("sha256=00")]
    public void IsValid_MalformedHeader_False(string? header) => GitHubWebhookSignature.IsValid("s3cret", Body, header).ShouldBeFalse();

    [Fact]
    [Trait("Id", "PL-T35")]
    public void IsValid_OtherSecretOrEmptySecret_False()
    {
        GitHubWebhookSignature.IsValid("s3cret", Body, GitHubWebhookSignature.Sign("other", Body)).ShouldBeFalse();
        GitHubWebhookSignature.IsValid("", Body, GitHubWebhookSignature.Sign("", Body)).ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "PL-T35")]
    public void Sign_KnownVector_MatchesGitHubDocs()
    {
        // GitHub's documented example: secret "It's a Secret to Everybody", payload "Hello, World!".
        GitHubWebhookSignature.Sign("It's a Secret to Everybody", Encoding.UTF8.GetBytes("Hello, World!"))
            .ShouldBe("sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17");
    }

    [Theory]
    [Trait("Id", "PL-T37")]
    [InlineData(PipelineRunStatus.Queued, null, PipelineRunStatus.InProgress, null, true)]
    [InlineData(PipelineRunStatus.InProgress, null, PipelineRunStatus.Completed, PipelineConclusion.Success, true)]
    [InlineData(PipelineRunStatus.Completed, PipelineConclusion.Success, PipelineRunStatus.InProgress, null, false)]
    [InlineData(PipelineRunStatus.Completed, PipelineConclusion.Success, PipelineRunStatus.Queued, null, false)]
    [InlineData(PipelineRunStatus.Completed, PipelineConclusion.Success, PipelineRunStatus.Completed, PipelineConclusion.Failure, false)]
    [InlineData(PipelineRunStatus.InProgress, null, PipelineRunStatus.InProgress, null, false)]
    [InlineData(PipelineRunStatus.Queued, null, PipelineRunStatus.Queued, PipelineConclusion.ActionRequired, true)]
    public void MovesForward_StatusPairs_OnlyForward(PipelineRunStatus current, PipelineConclusion? currentConclusion, PipelineRunStatus next, PipelineConclusion? nextConclusion, bool expected) =>
        PipelineEventProcessor.MovesForward(current, currentConclusion, next, nextConclusion).ShouldBe(expected);

    [Fact]
    [Trait("Id", "PL-T37")]
    public void ParseRun_WorkflowJobWaiting_QueuedActionRequired()
    {
        using var doc = JsonDocument.Parse("""
            {"workflow_job":{"run_id":5,"workflow_name":"payments-cd","name":"production","status":"waiting","conclusion":null,
             "html_url":"https://x/job/1","head_branch":"main","head_sha":"abc","started_at":"2026-11-28T14:52:01Z"}}
            """);

        var o = GitHubPayloadParser.ParseRun("d", "workflow_job", doc.RootElement, DateTimeOffset.UnixEpoch).ShouldHaveSingleItem();

        o.RunId.ShouldBe(5);
        o.Job.ShouldBe("production");
        o.Status.ShouldBe(PipelineRunStatus.Queued);
        o.Conclusion.ShouldBe(PipelineConclusion.ActionRequired);
        o.OccurredAt.ShouldBe(DateTimeOffset.Parse("2026-11-28T14:52:01Z"));
    }

    [Theory]
    [Trait("Id", "PL-T37")]
    [InlineData("""{"action":"closed","pull_request":{"merged":false,"head":{"ref":"sentinel/fix-INC-1"},"merge_commit_sha":"abc"}}""")]
    [InlineData("""{"action":"closed","pull_request":{"merged":true,"head":{"ref":"feature/x"},"merge_commit_sha":"abc"}}""")]
    [InlineData("""{"action":"opened","pull_request":{"merged":true,"head":{"ref":"sentinel/fix-INC-1"},"merge_commit_sha":"abc"}}""")]
    public void ParseMerged_NotAMergedFixPr_Null(string json)
    {
        using var doc = JsonDocument.Parse(json);

        GitHubPayloadParser.ParseMerged("d", "pull_request", doc.RootElement, "sentinel/fix-", DateTimeOffset.UnixEpoch).ShouldBeNull();
    }
}
