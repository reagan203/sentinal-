using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-07. Subclasses expose a way to move time (or the remote) so a run can be observed in every status.</summary>
[Trait("Category", "Contract")]
public abstract class PipelineGatewayContract
{
    protected abstract Task<IPipelineGateway> CreateSutAsync();

    /// <summary>Moves the run forward so the next GetRun observes the next stage.</summary>
    protected abstract Task AdvanceAsync();

    /// <summary>Returns the run id the gateway created for the last opened PR.</summary>
    protected abstract Task<long> LatestRunIdAsync();

    // A real (tiny) unified diff: the GitHub gateway builds its commit from the files the diff touches (PL-14).
    private const string Diff = """
        diff --git a/demo/PaymentsApi/src/PaymentProcessor.cs b/demo/PaymentsApi/src/PaymentProcessor.cs
        --- a/demo/PaymentsApi/src/PaymentProcessor.cs
        +++ b/demo/PaymentsApi/src/PaymentProcessor.cs
        @@ -1 +1 @@
        -var conn = await _dataSource.OpenConnectionAsync(ct);
        +await using var conn = await _dataSource.OpenConnectionAsync(ct);
        """;

    private static OpenPrRequest Request(string branch) => new(
        "repo-1", "INC-1042", branch, "Sentinel fix for INC-1042", "body", ["sentinel", "incident:INC-1042"], Diff, "9c41e2d");

    [Fact]
    [Trait("Id", "CT-07")]
    public async Task OpenPullRequest_NewBranch_ReturnsNumberAndUrl()
    {
        var sut = await CreateSutAsync();

        var pr = await sut.OpenPullRequestAsync(Request("sentinel/fix-INC-1042"), CancellationToken.None);

        pr.Number.ShouldBeGreaterThan(0);
        pr.Url.ShouldStartWith("https://");
        pr.Url.ShouldEndWith("/" + pr.Number);
        pr.Branch.ShouldBe("sentinel/fix-INC-1042");
    }

    [Fact]
    [Trait("Id", "CT-07")]
    public async Task OpenPullRequest_SameBranchTwice_ReturnsSamePr()
    {
        var sut = await CreateSutAsync();

        var first = await sut.OpenPullRequestAsync(Request("sentinel/fix-INC-2001"), CancellationToken.None);
        var second = await sut.OpenPullRequestAsync(Request("sentinel/fix-INC-2001"), CancellationToken.None);

        second.Number.ShouldBe(first.Number);
    }

    [Fact]
    [Trait("Id", "CT-07")]
    public async Task GetRun_OverTime_WalksQueuedInProgressCompleted()
    {
        var sut = await CreateSutAsync();
        await sut.OpenPullRequestAsync(Request("sentinel/fix-INC-3001"), CancellationToken.None);
        var runId = await LatestRunIdAsync();

        var seen = new List<PipelineRunStatus>();
        PipelineRunInfo run;
        var guard = 0;
        do
        {
            run = await sut.GetRunAsync(null, runId, CancellationToken.None);
            if (seen.Count == 0 || seen[^1] != run.Status)
            {
                seen.Add(run.Status);
            }

            Enum.IsDefined(run.Status).ShouldBeTrue();
            await AdvanceAsync();
        }
        while (run.Status != PipelineRunStatus.Completed && ++guard < 100);

        seen.ShouldBe([PipelineRunStatus.Queued, PipelineRunStatus.InProgress, PipelineRunStatus.Completed]);
        run.Conclusion.ShouldNotBeNull();
        run.Url.ShouldStartWith("https://");
    }
}
