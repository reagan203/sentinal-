using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents.CodeAnalysis;
using Sentinel.Application.Orchestration;
using Sentinel.Application.Patches;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.AgentTests.Orchestration;

/// <summary>PL-24: a service other than PaymentsApi is fixed, tested and shipped with its own settings.</summary>
[Trait("Category", "Agent")]
[Trait("Id", "PL-24")]
public sealed class AnyServiceTests
{
    private const string OrdersDiff = "--- a/services/orders/app/Orders.cs\n+++ b/services/orders/app/Orders.cs\n@@ -1 +1 @@\n-a\n+b\n";
    private static readonly string Repository = Guid.NewGuid().ToString();

    private static ServiceDelivery Orders() => new()
    {
        CodePath = "services/orders", PatchFolders = ["app", "specs"], SandboxImage = "sentinel-sandbox-orders:current",
        CiWorkflow = "orders-ci", CdWorkflow = "orders-cd",
    };

    private static OrchestrationHarness Harness(ServiceDelivery? delivery) =>
        new(services: new OneService(new ServiceContext("orders-api", Repository, ["staging", "production"], delivery)));

    [Fact]
    public async Task OtherService_OwnSettings_ReachSandboxPullRequestAndPipeline()
    {
        var h = Harness(Orders());
        h.Remediation.Default = _ => OrchestrationHarness.Proposal(OrdersDiff);
        var id = await h.AwaitingApprovalAsync();

        var sandbox = h.Sandbox.Requests.ShouldHaveSingleItem();
        sandbox.RepositoryId.ShouldBe(Repository);
        sandbox.Project!.SandboxImage.ShouldBe("sentinel-sandbox-orders:current");
        sandbox.Project.AllowedRoots.ShouldBe(["services/orders/app/", "services/orders/specs/"]);
        h.CodeAnalysis.Calls.ShouldAllBe(c => c.Project!.Path == "services/orders");

        await h.ApproveAsync(id);
        h.Gateway.Opened.ShouldHaveSingleItem().Project!.AllowedRoots.ShouldBe(sandbox.Project.AllowedRoots);

        await h.PipelineAsync(id, "payments-ci", PipelineRunStatus.Completed, PipelineConclusion.Success);
        h.State(id).ShouldBe(IncidentState.PullRequestOpened); // another service's workflow says nothing about this fix
        await h.PipelineAsync(id, "orders-ci", PipelineRunStatus.Completed, PipelineConclusion.Success);
        h.State(id).ShouldBe(IncidentState.DeployingStaging);
        await h.PipelineAsync(id, "orders-cd", PipelineRunStatus.Completed, PipelineConclusion.Failure);
        h.State(id).ShouldBe(IncidentState.Escalated);
    }

    [Fact]
    public async Task OtherService_PatchInAnotherServicesFolder_NeverReachesTheSandbox()
    {
        var h = Harness(Orders());
        var id = await h.NewIncidentAsync();

        await h.RunUntilAsync(id, IncidentState.Escalated); // the harness's default patch changes demo/PaymentsApi

        h.Sandbox.Requests.ShouldBeEmpty();
        h.Get(id).Remediations.ShouldBeEmpty();
    }

    [Fact]
    public async Task CodeStep_SettingsMissing_EscalatesNamingThem()
    {
        var delivery = Orders();
        (delivery.SandboxImage, delivery.CdWorkflow) = (null, null);
        var h = Harness(delivery);
        var id = await h.NewIncidentAsync(IncidentState.AnalyzingCode);

        await h.RunAsync(id);

        h.State(id).ShouldBe(IncidentState.Escalated);
        h.CodeAnalysis.Calls.ShouldBeEmpty();
        h.Events.OfType(IncidentEventTypes.IncidentEscalated).ShouldHaveSingleItem().Payload.ShouldContain("set its sandbox image, deployment workflow");
    }

    [Fact]
    public async Task Fix_IsTestedAndShippedOnTheCommitItWasWrittenAgainst()
    {
        var h = Harness(Orders());
        h.Remediation.Default = _ => OrchestrationHarness.Proposal(OrdersDiff);
        var reader = new OneCommitReader();
        var sut = new IncidentOrchestrator(h.Store, h.Events, h.Jobs, [h.Investigation, h.Diagnosis, h.CodeAnalysis, h.Remediation], h.Sandbox, h.Gateway,
            h.Verifier, h.Directory, h.Directory, new OneService(new ServiceContext("orders-api", Repository, null, Orders())), h.Meter, h.Clock,
            Options.Create(h.Options), NullLogger<IncidentOrchestrator>.Instance, h.Rollbacks, reader);
        var id = await h.NewIncidentAsync();
        for (var i = 0; i < 20 && h.State(id) != IncidentState.AwaitingApproval; i++)
            await sut.StartInvestigationAsync(id, CancellationToken.None);

        reader.Sha = new string('b', 40); // main moves on while a reviewer is reading
        await sut.OnApprovalAsync(h.Latest(id).Id, ApprovalDecision.Approved, CancellationToken.None);

        reader.Asked.ShouldBe(Repository);
        h.Sandbox.Requests.ShouldHaveSingleItem().BaseSha.ShouldBe(new string('a', 40));
        h.Gateway.Opened.ShouldHaveSingleItem().BaseSha.ShouldBe(new string('a', 40));
    }

    [Theory]
    [InlineData("demo/PaymentsApi/src/A.cs", false)]
    [InlineData("services/orders/app/A.cs", true)]
    [InlineData("services/orders/app/deep/er/A.py", true)]
    [InlineData("services/orders/A.cs", false)]
    [InlineData("services/orders/application/A.cs", false)]
    [InlineData("services/orders/app/package.json", false)]
    [InlineData("services/orders/app/Dockerfile", false)]
    [InlineData("services/orders/app/build.gradle.kts", false)]
    public void PatchPolicy_OtherServicesRoots_DecideThePath(string path, bool allowed) =>
        PatchPolicy.IsAllowedPath(path, new CodeProject("services/orders", ["app", "specs"]).AllowedRoots).ShouldBe(allowed);

    [Fact]
    public void PatchPolicy_NoProject_AllowsNothing()
    {
        PatchPolicy.IsAllowedPath("src/A.cs", null).ShouldBeFalse();
        PatchPolicy.IsAllowedPath("src/A.cs", [""]).ShouldBeFalse();
        PatchPolicy.IsAllowedPath("src/A.cs", new CodeProject(CodeProject.Root, ["src"]).AllowedRoots).ShouldBeTrue();
        new CodeProject("a", ["..", "/src", ".github", "ok"]).AllowedRoots.ShouldBe(["a/ok/"]);
    }

    [Fact]
    public async Task Agents_OtherService_PromptNamesItsFoldersAndRefusesOthers()
    {
        var llm = new CapturingLlm("""{"succeeded":true,"summary":"s","file":"demo/PaymentsApi/src/A.cs","method":"M","line_start":1,"line_end":2,"root_cause_description":"r","confidence":0.9,"next_actions":[]}""");
        var ctx = IncidentFactory.MakeCtx() with { Project = new CodeProject("services/orders", ["app"]) };

        var result = await new CodeAnalysisAgent(llm, new ManualClock(), new OneCommitReader(), NullLogger<CodeAnalysisAgent>.Instance).ExecuteAsync(ctx, CancellationToken.None);

        llm.Prompt.ShouldContain("services/orders/app/**");
        llm.Prompt.ShouldNotContain("demo/PaymentsApi");
        result.Succeeded.ShouldBeFalse();
        result.Summary.ShouldContain("outside the allowed roots (services/orders/app/)");
    }

    private sealed class OneService(ServiceContext service) : IServiceDirectory
    {
        public Task<ServiceContext> GetAsync(Guid serviceId, CancellationToken ct) => Task.FromResult(service);
    }

    private sealed class CapturingLlm(string answer) : ILlmProvider
    {
        public string Prompt { get; private set; } = string.Empty;

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            Prompt = request.Prompt;
            return Task.FromResult(new LlmResponse("test", answer, 1, 1));
        }
    }

    private sealed class OneCommitReader : IRepositoryReader
    {
        public string Sha { get; set; } = new('a', 40);
        public string? Asked { get; private set; }

        public Task<RepoFile?> GetFileAsync(string repoId, string path, string? gitRef, CancellationToken ct) => Task.FromResult<RepoFile?>(null);

        public Task<IReadOnlyList<CommitInfo>> GetRecentCommitsAsync(string repoId, int count, CancellationToken ct)
        {
            Asked = repoId;
            return Task.FromResult<IReadOnlyList<CommitInfo>>([new CommitInfo(Sha, "m", "a", DateTimeOffset.UnixEpoch, ["services/orders/app/Orders.cs"])]);
        }

        public Task<string> GetCommitDiffAsync(string repoId, string sha, CancellationToken ct) => Task.FromResult("diff");
    }
}
