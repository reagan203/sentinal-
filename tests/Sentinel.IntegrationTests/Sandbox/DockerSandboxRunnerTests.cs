using Docker.DotNet;
using Docker.DotNet.Models;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.IntegrationTests.Sandbox;

[Trait("Category", "Integration")]
public sealed class DockerSandboxRunnerTests
{
    [Fact]
    [Trait("Id", "PL-T30")]
    public async Task Run_KnownGoodFix_PassedWithCountsAndLogs()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);

        var result = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.GoodDiff), TestContext.Current.CancellationToken);

        result.Outcome.ShouldBe(ValidationOutcome.Passed, result.Logs);
        result.Passed.ShouldBeGreaterThan(0);
        result.Failed.ShouldBe(0);
        result.FailedTests.ShouldBeEmpty();
        result.Logs.ShouldContain("Build succeeded");
        result.DurationMs.ShouldBeLessThan(90_000);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Run_ServiceInAnotherFolder_ItsOwnCodeIsBuiltAndTested()
    {
        var ct = TestContext.Current.CancellationToken;
        var env = await SandboxTestEnvironment.MovedToAsync(await SandboxTestEnvironment.EnsureAsync(), "services/orders");
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);
        var orders = SandboxTestEnvironment.Project with { Path = "services/orders" };

        var good = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.GoodDiff) with { Project = orders }, ct);
        var wrong = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.WrongDiff) with { Project = orders }, ct);

        good.Outcome.ShouldBe(ValidationOutcome.Passed, good.Logs);
        good.Passed.ShouldBeGreaterThan(0);
        wrong.Outcome.ShouldBe(ValidationOutcome.Failed, wrong.Logs);
        wrong.FailedTests.ShouldBe([ScriptedSandboxRunner.RegressionTest]);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Run_NoProjectOrUnusableImage_NeverStartsAContainer()
    {
        var ct = TestContext.Current.CancellationToken;
        var env = await SandboxTestEnvironment.EnsureAsync();
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);
        var started = false;
        sut.RunStarted = _ => { started = true; return Task.CompletedTask; };
        var request = SandboxTestEnvironment.Request(env, env.GoodDiff);

        var none = await sut.RunAsync(request with { Project = null }, ct);
        var foreign = await sut.RunAsync(request with { Project = SandboxTestEnvironment.Project with { SandboxImage = "postgres:16-alpine" } }, ct);
        var otherFolder = await sut.RunAsync(request with { Project = SandboxTestEnvironment.Project with { PatchFolders = ["tests"] } }, ct);

        none.Outcome.ShouldNotBe(ValidationOutcome.Passed);
        foreign.Logs.ShouldContain("not a local sentinel-sandbox-* image");
        otherFolder.Outcome.ShouldBe(ValidationOutcome.Failed);
        otherFolder.Logs.ShouldContain("patch rejected");
        started.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "PL-T31")]
    public async Task Run_WrongFix_FailedWithRegressionTestName()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);

        var result = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.WrongDiff), TestContext.Current.CancellationToken);

        result.Outcome.ShouldBe(ValidationOutcome.Failed, result.Logs);
        result.Failed.ShouldBe(1);
        result.FailedTests.ShouldBe([ScriptedSandboxRunner.RegressionTest]);
        result.Logs.ShouldContain($"FAILED {ScriptedSandboxRunner.RegressionTest}");
    }

    [Fact]
    [Trait("Id", "PL-T32")]
    public async Task Run_DuringRun_LockedDownOfflineAndCleanedUp()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        var ct = TestContext.Current.CancellationToken;
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);
        string? runId = null;
        ContainerInspectResponse? sandbox = null;
        NetworkResponse? network = null;
        sut.RunStarted = async id =>
        {
            runId = id;
            sandbox = await docker.Containers.InspectContainerAsync($"sbx-{id}", ct);
            network = await docker.Networks.InspectNetworkAsync($"sbx-{id}", ct);
        };

        var result = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.GoodDiff), ct);

        runId.ShouldNotBeNull();
        var inspected = sandbox.ShouldNotBeNull();
        var net = network.ShouldNotBeNull();
        var host = inspected.HostConfig.ShouldNotBeNull();
        host.Memory.ShouldBe(1024L * 1024 * 1024);
        host.MemorySwap.ShouldBe(1024L * 1024 * 1024);
        host.NanoCPUs.ShouldBe(2_000_000_000);
        host.PidsLimit.ShouldBe(512);
        host.ReadonlyRootfs.ShouldBeTrue();
        host.Privileged.ShouldBeFalse();
        host.CapDrop.ShouldContain("ALL");
        host.SecurityOpt.ShouldContain("no-new-privileges");
        (host.Binds ?? []).ShouldBeEmpty();
        inspected.Mounts.ShouldAllBe(m => m.Type == "volume" || m.Type == "tmpfs");
        inspected.Mounts.ShouldNotContain(m => (m.Source ?? "").Contains("docker.sock"));
        var config = inspected.Config.ShouldNotBeNull();
        config.User.ShouldBe("10001:10001");
        config.Image.ShouldBe(SandboxTestEnvironment.Image);
        net.Internal.ShouldBeTrue();

        // The probe test tries https://api.nuget.org and passes only when that fails: Passed means no internet.
        result.Outcome.ShouldBe(ValidationOutcome.Passed, result.Logs);
        result.FailedTests.ShouldNotContain(t => t.Contains("SandboxProbeTests"));

        var filter = new Dictionary<string, IDictionary<string, bool>>
        {
            ["label"] = new Dictionary<string, bool> { [$"sentinel.run={runId}"] = true },
        };
        (await docker.Containers.ListContainersAsync(new ContainersListParameters { All = true, Filters = filter }, ct)).ShouldBeEmpty();
        ((await docker.Volumes.ListAsync(new VolumesListParameters { Filters = filter }, ct)).Volumes ?? []).ShouldBeEmpty();
        (await docker.Networks.ListNetworksAsync(new NetworksListParameters { Filters = filter }, ct)).ShouldBeEmpty();
    }

    [Fact]
    [Trait("Id", "PL-T31")]
    public async Task Run_PatchTouchesProjectFile_FailedWithoutStartingContainers()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);
        var started = false;
        sut.RunStarted = _ =>
        {
            started = true;
            return Task.CompletedTask;
        };
        const string diff = """
            diff --git a/demo/PaymentsApi/src/PaymentsApi.csproj b/demo/PaymentsApi/src/PaymentsApi.csproj
            --- a/demo/PaymentsApi/src/PaymentsApi.csproj
            +++ b/demo/PaymentsApi/src/PaymentsApi.csproj
            @@ -1,1 +1,1 @@
            -<Project Sdk="Microsoft.NET.Sdk">
            +<Project Sdk="Microsoft.NET.Sdk.Web">
            """;

        var result = await sut.RunAsync(SandboxTestEnvironment.Request(env, diff), TestContext.Current.CancellationToken);

        result.Outcome.ShouldBe(ValidationOutcome.Failed);
        result.Logs.ShouldContain("patch rejected");
        started.ShouldBeFalse();
    }

    [Fact]
    [Trait("Id", "PL-T30")]
    public async Task Run_TimeoutExceeded_InconclusiveAndCleanedUp()
    {
        var env = await SandboxTestEnvironment.EnsureAsync();
        var ct = TestContext.Current.CancellationToken;
        using var docker = SandboxTestEnvironment.CreateDockerClient();
        var sut = SandboxTestEnvironment.CreateRunner(env, docker);
        string? runId = null;
        sut.RunStarted = id =>
        {
            runId = id;
            return Task.CompletedTask;
        };

        var result = await sut.RunAsync(SandboxTestEnvironment.Request(env, env.GoodDiff) with { Timeout = TimeSpan.FromSeconds(2) }, ct);

        result.Outcome.ShouldBe(ValidationOutcome.Inconclusive);
        result.Logs.ShouldContain("timeout after 2 s");
        var filter = new Dictionary<string, IDictionary<string, bool>>
        {
            ["label"] = new Dictionary<string, bool> { [$"sentinel.run={runId}"] = true },
        };
        (await docker.Containers.ListContainersAsync(new ContainersListParameters { All = true, Filters = filter }, ct)).ShouldBeEmpty();
    }
}
