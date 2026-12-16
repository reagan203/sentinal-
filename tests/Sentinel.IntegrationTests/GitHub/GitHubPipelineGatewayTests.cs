using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.GitHub;

/// <summary>PL-T33 and PL-T34: the real IPipelineGateway against a stateful fake of api.github.com (WireMock.Net).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class GitHubPipelineGatewayTests(PostgresFixture postgres)
{
    private const string BaseSha = "9c41e2d000000000000000000000000000000000";
    private static readonly Guid RemediationId = Guid.Parse("c0ffee00-0000-4000-8000-000000000203");

    private const string Diff = """
        diff --git a/demo/PaymentsApi/src/PaymentProcessor.cs b/demo/PaymentsApi/src/PaymentProcessor.cs
        --- a/demo/PaymentsApi/src/PaymentProcessor.cs
        +++ b/demo/PaymentsApi/src/PaymentProcessor.cs
        @@ -1,3 +1,3 @@
        -var conn = await _dataSource.OpenConnectionAsync(ct);
        +await using var conn = await _dataSource.OpenConnectionAsync(ct);
        diff --git a/demo/PaymentsApi/tests/PaymentsApi.Tests/PoolRegressionTests.cs b/demo/PaymentsApi/tests/PaymentsApi.Tests/PoolRegressionTests.cs
        new file mode 100644
        --- /dev/null
        +++ b/demo/PaymentsApi/tests/PaymentsApi.Tests/PoolRegressionTests.cs
        @@ -0,0 +1,1 @@
        +public class PoolRegressionTests { }
        """;

    private static OpenPrRequest Request(string diff = Diff)
    {
        var body = PullRequestBody.Build(new PullRequestBodyModel("INC-1042", "release DB connections in ProcessPaymentAsync",
            "connections opened in ProcessPaymentAsync are not disposed (commit 9c41e2d).", 0.91m,
            ["pool at 100% (metric e1)", "\"Timeout acquiring database connection\" x 312 (log e4)", "db.connect spans > 30 s (trace e9)"],
            1, 3, 1, 48, 0, "low; behaviour unchanged except connection lifetime", RemediationId));
        return new OpenPrRequest("repo-1", "INC-1042", "sentinel/fix-INC-1042", PullRequestBody.Title("INC-1042", "release DB connections in ProcessPaymentAsync"),
            body, PullRequestBody.Labels("INC-1042"), diff, BaseSha);
    }

    [Fact]
    [Trait("Id", "PL-T33")]
    public async Task OpenPullRequest_NewFix_CreatesBranchCommitPrWithA3BodyMarkerAndLabels()
    {
        var ct = TestContext.Current.CancellationToken;
        using var github = new FakeGitHub();
        var workspace = new StubWorkspace();
        var sut = github.CreateGateway(await postgres.CreateMigratedDatabaseAsync(), workspace);

        var pr = await sut.OpenPullRequestAsync(Request(), ct);

        pr.Number.ShouldBe(57);
        pr.Url.ShouldBe("https://github.com/acme/payments/pull/57");
        pr.Branch.ShouldBe("sentinel/fix-INC-1042");
        github.Refs["sentinel/fix-INC-1042"].ShouldBe(pr.HeadSha);
        github.Count("POST", "/repos/acme/payments/git/blobs").ShouldBe(2);
        var tree = github.Calls.Single(c => c.Call == "POST /repos/acme/payments/git/trees").Body;
        tree.ShouldContain("\"base_tree\":\"base-tree\"");
        tree.ShouldContain("demo/PaymentsApi/tests/PaymentsApi.Tests/PoolRegressionTests.cs");
        var commit = JsonDocument.Parse(github.Calls.Single(c => c.Call == "POST /repos/acme/payments/git/commits").Body).RootElement;
        commit.GetProperty("message").GetString().ShouldBe("INC-1042: Sentinel fix for INC-1042: release DB connections in ProcessPaymentAsync");
        commit.GetProperty("parents")[0].GetString().ShouldBe(BaseSha);
        commit.GetProperty("message").GetString()!.ShouldNotContain("Co-Authored-By", Case.Insensitive);

        var created = github.Pulls.Single();
        var body = created["body"]!.GetValue<string>();
        foreach (var heading in new[] { "## Sentinel fix for INC-1042:", "**Root cause (confidence 0.91):**", "**Evidence:**", "**Change:**", "**Sandbox:** 48 passed, 0 failed", "**Risk:**" })
        {
            body.ShouldContain(heading);
        }

        body.ShouldContain($"<!-- sentinel:remediation={RemediationId} -->");
        body.ShouldContain("(metric e1)");
        created["base"]!["ref"]!.GetValue<string>().ShouldBe("main");
        created["labels"]!.AsArray().Select(l => l!["name"]!.GetValue<string>()).ShouldBe(["sentinel", "incident:INC-1042"], ignoreOrder: true);
        github.Count("POST", "/repos/acme/payments/labels").ShouldBe(1); // only the incident label is created
        workspace.Created.ShouldBe(1);
        github.Calls.ShouldAllBe(c => c.Authorization == $"Bearer {FakeGitHub.Token}");
    }

    [Fact]
    [Trait("Id", "PL-T33")]
    public async Task OpenPullRequest_SameAttemptAgain_NoCreateCallsSamePr()
    {
        var ct = TestContext.Current.CancellationToken;
        using var github = new FakeGitHub();
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var first = await github.CreateGateway(cs).OpenPullRequestAsync(Request(), ct);
        var callsBefore = github.Calls.Count;

        // A retried job, possibly in another worker: a fresh gateway on the same database.
        var second = await github.CreateGateway(cs).OpenPullRequestAsync(Request(), ct);
        var concurrent = await Task.WhenAll(
            github.CreateGateway(cs).OpenPullRequestAsync(Request(), ct),
            github.CreateGateway(cs).OpenPullRequestAsync(Request(), ct));

        second.ShouldBe(first);
        concurrent.ShouldAllBe(p => p == first);
        github.Calls.Count.ShouldBe(callsBefore); // O1: no GitHub calls at all, so certainly no create calls
        github.Pulls.Count.ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-T33")]
    public async Task OpenPullRequest_NewAttemptOnOpenPr_ForceUpdatesFixBranchKeepsPr()
    {
        var ct = TestContext.Current.CancellationToken;
        using var github = new FakeGitHub();
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var first = await github.CreateGateway(cs).OpenPullRequestAsync(Request(), ct);

        var retry = await github.CreateGateway(cs).OpenPullRequestAsync(Request(Diff.Replace("await using var conn", "using var conn", StringComparison.Ordinal)), ct);

        retry.Number.ShouldBe(first.Number);
        retry.HeadSha.ShouldNotBe(first.HeadSha);
        github.Refs["sentinel/fix-INC-1042"].ShouldBe(retry.HeadSha);
        github.Count("PATCH", "/repos/acme/payments/git/refs/heads/sentinel/fix-INC-1042").ShouldBe(1);
        github.Count("POST", "/repos/acme/payments/pulls").ShouldBe(1);
        github.Pulls.Single()["head"]!["sha"]!.GetValue<string>().ShouldBe(retry.HeadSha);
    }

    [Fact]
    [Trait("Id", "PL-T33")]
    public async Task OpenPullRequest_BranchOutsideFixPrefix_RefusedWithoutCalls()
    {
        var ct = TestContext.Current.CancellationToken;
        using var github = new FakeGitHub();
        var sut = github.CreateGateway(await postgres.CreateMigratedDatabaseAsync());

        await Should.ThrowAsync<ArgumentException>(() => sut.OpenPullRequestAsync(Request() with { BranchName = "main" }, ct));

        github.Calls.ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "PL-T34")]
    public async Task DispatchWorkflow_WithKey_PostsInputsOnceAndFindsRun()
    {
        var ct = TestContext.Current.CancellationToken;
        using var github = new FakeGitHub();
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var inputs = new Dictionary<string, string>
        {
            ["image_tag"] = "1.4.1-ab12cd3", ["environment"] = "production", ["incident_key"] = "INC-1042", ["idempotency_key"] = "rollback:7f9c",
        };

        await github.CreateGateway(cs).DispatchWorkflowAsync(null, "rollback.yml", inputs, ct);
        await github.CreateGateway(cs).DispatchWorkflowAsync(null, "rollback.yml", inputs, ct); // a double click or a retry

        github.Count("POST", "/repos/acme/payments/actions/workflows/rollback.yml/dispatches").ShouldBe(1);
        var sent = JsonDocument.Parse(github.Calls.Single(c => c.Call.EndsWith("/dispatches", StringComparison.Ordinal)).Body).RootElement;
        sent.GetProperty("ref").GetString().ShouldBe("main");
        sent.GetProperty("inputs").GetProperty("idempotency_key").GetString().ShouldBe("rollback:7f9c");
        sent.GetProperty("inputs").GetProperty("image_tag").GetString().ShouldBe("1.4.1-ab12cd3");
        sent.GetProperty("inputs").GetProperty("environment").GetString().ShouldBe("production");

        await using var db = PostgresFixture.CreateContext(cs);
        var row = db.IdempotencyKeys.Single(k => k.Key == "dispatch:rollback.yml:rollback:7f9c");
        JsonDocument.Parse(row.Result).RootElement.GetProperty("runId").GetInt64().ShouldBe(github.RunIds.Single());
        github.Count("GET", "/repos/acme/payments/actions/workflows/rollback.yml/runs").ShouldBe(1); // the second call needed nothing
    }

    [Fact]
    [Trait("Id", "PL-T34")]
    public async Task DispatchWorkflow_WithoutIdempotencyKey_Throws()
    {
        using var github = new FakeGitHub();
        var sut = github.CreateGateway(await postgres.CreateMigratedDatabaseAsync());

        await Should.ThrowAsync<ArgumentException>(() =>
            sut.DispatchWorkflowAsync(null, "rollback.yml", new Dictionary<string, string> { ["image_tag"] = "1.4.1-ab12cd3" }, TestContext.Current.CancellationToken));

        github.Calls.ShouldBeEmpty();
    }

    public static TheoryData<string, string?, PipelineRunStatus, PipelineConclusion?> RunStates => new()
    {
        { "queued", null, PipelineRunStatus.Queued, null },
        { "requested", null, PipelineRunStatus.Queued, null },
        { "pending", null, PipelineRunStatus.Queued, null },
        { "in_progress", null, PipelineRunStatus.InProgress, null },
        { "waiting", null, PipelineRunStatus.Queued, PipelineConclusion.ActionRequired },
        { "completed", "success", PipelineRunStatus.Completed, PipelineConclusion.Success },
        { "completed", "failure", PipelineRunStatus.Completed, PipelineConclusion.Failure },
        { "completed", "cancelled", PipelineRunStatus.Completed, PipelineConclusion.Cancelled },
        { "completed", "skipped", PipelineRunStatus.Completed, PipelineConclusion.Skipped },
        { "completed", "timed_out", PipelineRunStatus.Completed, PipelineConclusion.TimedOut },
        { "completed", "action_required", PipelineRunStatus.Completed, PipelineConclusion.ActionRequired },
        { "completed", "neutral", PipelineRunStatus.Completed, PipelineConclusion.Neutral },
        { "completed", "stale", PipelineRunStatus.Completed, PipelineConclusion.Stale },
    };

    [Theory]
    [MemberData(nameof(RunStates))]
    [Trait("Id", "PL-T34")]
    public async Task GetRun_EachGitHubState_MapsToContractEnums(string status, string? conclusion, PipelineRunStatus expected, PipelineConclusion? expectedConclusion)
    {
        using var github = new FakeGitHub();
        var sut = github.CreateGateway(await postgres.CreateMigratedDatabaseAsync());
        var id = github.AddRun("payments-cd", status, conclusion, ("build", "completed", "success"), ("production", status, conclusion));

        var run = await sut.GetRunAsync(null, id, TestContext.Current.CancellationToken);

        run.RunId.ShouldBe(id);
        run.Workflow.ShouldBe("payments-cd");
        run.Status.ShouldBe(expected);
        run.Conclusion.ShouldBe(expectedConclusion);
        run.Url.ShouldBe($"https://github.com/acme/payments/actions/runs/{id}");
        run.Jobs.Count.ShouldBe(2);
        run.Jobs[0].ShouldBe(new PipelineJobInfo("build", PipelineRunStatus.Completed, PipelineConclusion.Success, run.Jobs[0].Url));
        run.Jobs[1].Status.ShouldBe(expected);
        run.Jobs[1].Conclusion.ShouldBe(expectedConclusion);
    }

    [Fact]
    [Trait("Id", "PL-T34")]
    public async Task GetRun_UnknownRun_NotFound()
    {
        using var github = new FakeGitHub();
        var sut = github.CreateGateway(await postgres.CreateMigratedDatabaseAsync());

        await Should.ThrowAsync<NotFoundException>(() => sut.GetRunAsync(null, 424242, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Id", "PL-T33")]
    public void DiffPaths_AddChangeDeleteRename_Parsed()
    {
        var paths = UnifiedDiffPaths.Parse(Diff + "\n" + """
            diff --git a/old.txt b/old.txt
            deleted file mode 100644
            --- a/old.txt
            +++ /dev/null
            diff --git a/a.cs b/b.cs
            rename from a.cs
            rename to b.cs
            """);

        paths.ShouldContain(new UnifiedDiffPaths.Change("demo/PaymentsApi/src/PaymentProcessor.cs", false));
        paths.ShouldContain(new UnifiedDiffPaths.Change("demo/PaymentsApi/tests/PaymentsApi.Tests/PoolRegressionTests.cs", false));
        paths.ShouldContain(new UnifiedDiffPaths.Change("old.txt", true));
        paths.ShouldContain(new UnifiedDiffPaths.Change("a.cs", true));
        paths.ShouldContain(new UnifiedDiffPaths.Change("b.cs", false));
    }
}
