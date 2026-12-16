using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Deployments;

/// <summary>PL-T38: POST /deployments, the gate endpoint and deploy/sentinel-gate.sh (and its .ps1 twin) end to end.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class DeploymentGateTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("Id", "PL-T38")]
    public async Task Post_SameRunAndEnvironmentTwice_201Then200SameDeploymentOneRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = PipelineClient(api);
        var report = Report(seed.Remediation, runId: 1188234);

        var first = await client.PostAsJsonAsync("/api/v1/deployments", report, ct);
        var second = await client.PostAsJsonAsync("/api/v1/deployments", report, ct);
        var production = await client.PostAsJsonAsync("/api/v1/deployments", report with { environment = "production" }, ct);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        production.StatusCode.ShouldBe(HttpStatusCode.Created); // same run, other environment: a new deployment
        var created = await JsonAsync(first, ct);
        var id = created.GetProperty("id").GetGuid();
        (await JsonAsync(second, ct)).GetProperty("id").GetGuid().ShouldBe(id);
        created.GetProperty("verificationUrl").GetString().ShouldBe($"/api/v1/deployments/{id}/verification");
        first.Headers.Location!.ToString().ShouldEndWith($"/api/v1/deployments/{id}");

        using var viewer = api.CreateClientAs(UserRole.Viewer); // reads use the normal JWT; the pipeline token only reaches the gate routes
        (await client.GetAsync($"/api/v1/deployments/{id}", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var deployment = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/deployments/{id}", ct);
        deployment.GetProperty("version").GetString().ShouldBe("1.4.3");
        deployment.GetProperty("commitSha").GetString().ShouldBe("9c41e2d");
        deployment.GetProperty("environment").GetString().ShouldBe("staging");
        deployment.GetProperty("environmentId").GetGuid().ShouldBe(seed.Staging);
        deployment.GetProperty("imageTag").GetString().ShouldBe("ghcr.io/acme/payments-api:1.4.3-9c41e2d");
        deployment.GetProperty("type").GetString().ShouldBe("Fix");
        deployment.GetProperty("status").GetString().ShouldBe("Succeeded");
        deployment.GetProperty("triggeredBy").GetString().ShouldBe("github-actions#1188234");

        (await CountAsync(cs, """SELECT count(*) FROM "Deployments" """, ct)).ShouldBe(2);
        (await CountAsync(cs, """SELECT count(*) FROM "Jobs" WHERE "Kind" = 'deployment.recorded'""", ct)).ShouldBe(2);
        (await CountAsync(cs, $"""SELECT count(*) FROM "Deployments" WHERE "RemediationId" = '{seed.Remediation}' AND "ExternalRunId" = 1188234""", ct)).ShouldBe(2);

        var events = api.Services.GetRequiredService<RecordingEventPublisher>().Events.Where(e => e.Type == IncidentEventTypes.DeploymentRecorded).ToList();
        events.Count.ShouldBe(2); // one per new deployment; the repeat publishes nothing
        events.ShouldAllBe(e => e.IncidentId == seed.Incident);
        using var payload = JsonDocument.Parse(events[0].Payload);
        payload.RootElement.GetProperty("deploymentId").GetGuid().ShouldBe(id);
        payload.RootElement.GetProperty("environment").GetString().ShouldBe("staging");

        var staging = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/services/{seed.Service}/deployments?environment=staging", ct);
        staging.GetArrayLength().ShouldBe(1);
        staging[0].GetProperty("id").GetGuid().ShouldBe(id);
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/services/{seed.Service}/deployments", ct)).GetArrayLength().ShouldBe(2);
        (await viewer.GetAsync($"/api/v1/services/{Guid.NewGuid()}/deployments", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await viewer.GetAsync($"/api/v1/services/{seed.Service}/deployments?environment=qa", ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Verification_RealVerifier_TheApiMeasuresTheServiceItself()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs, new Dictionary<string, string?> { ["Sentinel:Adapters:Verifier"] = "Real" });
        using var client = PipelineClient(api);
        var id = (await JsonAsync(await client.PostAsJsonAsync("/api/v1/deployments", Report(null, 42), ct), ct)).GetProperty("id").GetGuid();

        var response = await client.GetAsync($"/api/v1/deployments/{id}/verification", ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var verification = await JsonAsync(response, ct);
        verification.GetProperty("deploymentId").GetGuid().ShouldBe(id);
        (verification.GetProperty("reason").GetString() ?? "").ShouldNotContain("[simulated]");
    }

    [Fact]
    [Trait("Id", "PL-T38")]
    public async Task Post_InvalidReports_400Or404AndNothingStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var seed = await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        using var client = PipelineClient(api);
        var valid = Report(null, runId: 7);

        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { commitSha = "xyz" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { imageTag = "ghcr.io/acme/payments-api:latest" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { environment = "qa" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { type = "Hotfix" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var unknownService = await client.PostAsJsonAsync("/api/v1/deployments", valid with { serviceId = "orders-api" }, ct);
        unknownService.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknownService.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { remediationId = Guid.NewGuid().ToString() }, ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/api/v1/deployments", valid with { serviceId = seed.Service.ToString(), pipelineRunId = 8 }, ct)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await CountAsync(cs, """SELECT count(*) FROM "Deployments" """, ct)).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-T38")]
    public async Task Post_WithoutPipelineTokenOrAsViewer_401Or403()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        using var anonymous = api.CreateClient();
        using var wrongToken = api.CreateClient();
        wrongToken.DefaultRequestHeaders.Authorization = new("Bearer", "not-the-pipeline-token-0000");
        using var viewer = api.CreateClientAs(UserRole.Viewer);
        using var approver = api.CreateClientAs(UserRole.Approver);

        (await anonymous.PostAsJsonAsync("/api/v1/deployments", Report(null, 1), ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await wrongToken.PostAsJsonAsync("/api/v1/deployments", Report(null, 1), ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.PostAsJsonAsync("/api/v1/deployments", Report(null, 1), ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await approver.PostAsJsonAsync("/api/v1/deployments", Report(null, 1), ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await anonymous.GetAsync($"/api/v1/deployments/{Guid.NewGuid()}/verification", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.GetAsync($"/api/v1/deployments/{Guid.NewGuid()}/verification", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Id", "PL-T38")]
    public async Task Verification_VerdictStoredOnce_NeverFlips_PendingNotStored()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        var verifier = Substitute.For<IDeploymentVerifier>();
        var baseline = new Dictionary<string, double> { ["errorRate"] = 0.428, ["p95Ms"] = 3120, ["poolPct"] = 100 };
        var post = new Dictionary<string, double> { ["errorRate"] = 0.004, ["p95Ms"] = 180, ["poolPct"] = 22, ["requests"] = 600 };
        verifier.VerifyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(
            new VerificationResult(VerificationResultKind.Pending, baseline, new Dictionary<string, double>(), "window"),
            new VerificationResult(VerificationResultKind.Passed, baseline, post, "error rate -42.4 pts"),
            new VerificationResult(VerificationResultKind.Failed, baseline, baseline, "flipped"));
        await using var api = new SentinelApiFactory(cs);
        await using var host = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(verifier)));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.PipelineToken);
        var id = (await JsonAsync(await client.PostAsJsonAsync("/api/v1/deployments", Report(null, 42), ct), ct)).GetProperty("id").GetGuid();

        var pending = await client.GetFromJsonAsync<JsonElement>($"/api/v1/deployments/{id}/verification", ct);
        var passed = await client.GetFromJsonAsync<JsonElement>($"/api/v1/deployments/{id}/verification", ct);
        var again = await client.GetFromJsonAsync<JsonElement>($"/api/v1/deployments/{id}/verification", ct);

        pending.GetProperty("result").GetString().ShouldBe("Pending");
        passed.GetProperty("result").GetString().ShouldBe("Passed");
        passed.GetProperty("deploymentId").GetGuid().ShouldBe(id);
        passed.GetProperty("reason").GetString().ShouldBe("error rate -42.4 pts");
        passed.GetProperty("baseline").GetProperty("errorRate").GetDouble().ShouldBe(0.428);
        passed.GetProperty("post").GetProperty("p95Ms").GetDouble().ShouldBe(180);
        passed.GetProperty("post").GetProperty("requests").GetInt64().ShouldBe(600);
        again.GetProperty("result").GetString().ShouldBe("Passed");
        again.GetProperty("checkedAt").GetDateTimeOffset().ShouldBe(passed.GetProperty("checkedAt").GetDateTimeOffset());
        await verifier.Received(2).VerifyAsync(id, Arg.Any<CancellationToken>()); // the third read came from the database
        (await CountAsync(cs, """SELECT count(*) FROM "DeploymentVerifications" """, ct)).ShouldBe(1);
        (await client.GetAsync($"/api/v1/deployments/{Guid.NewGuid()}/verification", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    public static TheoryData<string, string, int, int> GateCases => new()
    {
        { "bash", "Passed", 0, 0 },
        { "bash", "Failed", 0, 1 },
        { "bash", "Inconclusive", 0, 1 },
        { "bash", "Passed", 3600, 1 }, // never decides: the gate gives up after GATE_TIMEOUT_SECONDS
        { "powershell", "Passed", 0, 0 },
        { "powershell", "Failed", 0, 1 },
        { "powershell", "Inconclusive", 0, 1 },
        { "powershell", "Passed", 3600, 1 },
    };

    [Theory]
    [MemberData(nameof(GateCases))]
    [Trait("Id", "PL-T38")]
    public async Task GateScript_FakeVerifierVerdict_ExitCodeMatches(string shell, string verdict, int pendingSeconds, int expectedExit)
    {
        var ct = TestContext.Current.CancellationToken;
        var command = GateCommand(shell);
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs, new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Verifier"] = "Fake",
            ["Sentinel:FakeVerifier:Result"] = verdict,
            ["Sentinel:FakeVerifier:PendingSeconds"] = pendingSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        api.UseKestrel(0);
        api.StartServer();
        var baseUrl = api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()
            .Replace("[::]", "127.0.0.1", StringComparison.Ordinal).Replace("localhost", "127.0.0.1", StringComparison.Ordinal);
        using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.PipelineToken);
        var id = (await JsonAsync(await client.PostAsJsonAsync("/api/v1/deployments", Report(null, 99), ct), ct)).GetProperty("id").GetString()!;

        var (exit, output) = await RunAsync(command, id, baseUrl, ct);

        exit.ShouldBe(expectedExit, output);
        if (expectedExit == 0)
        {
            output.ShouldContain("gate: Passed");
        }
        else if (pendingSeconds == 0)
        {
            output.ShouldContain($"gate: {verdict}");
            output.ShouldContain("baseline: error");
        }
        else
        {
            output.ShouldContain("no verdict");
        }
    }

    private static (string File, string[] Args)? ResolveBash()
    {
        // On Windows prefer Git Bash: C:\Windows\System32\bash.exe is WSL, which cannot reach the test server's loopback.
        var candidates = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[] { @"C:\Program Files\Git\bin\bash.exe", @"C:\Program Files\Git\usr\bin\bash.exe" }
            : new[] { "/bin/bash", "/usr/bin/bash" };
        var bash = candidates.FirstOrDefault(File.Exists);
        if (bash is null || Run(bash, ["-c", "command -v jq && command -v curl"]) != 0)
        {
            return null;
        }

        return (bash, [RepoPaths.File("deploy", "sentinel-gate.sh").Replace('\\', '/')]);
    }

    private static (string File, string[] Args) GateCommand(string shell)
    {
        if (shell == "bash")
        {
            return ResolveBash() ?? throw SkipException("bash with jq and curl is not available here; CI (ubuntu-latest) runs this case.");
        }

        var pwsh = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "powershell.exe" : "pwsh";
        if (Run(pwsh, ["-NoProfile", "-Command", "exit 0"]) != 0)
        {
            throw SkipException($"{pwsh} is not available here.");
        }

        return (pwsh, ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", RepoPaths.File("deploy", "sentinel-gate.ps1")]);
    }

    private static Exception SkipException(string reason)
    {
        Assert.Skip(reason);
        return new InvalidOperationException(reason); // not reached
    }

    private static async Task<(int Exit, string Output)> RunAsync((string File, string[] Args) command, string id, string baseUrl, CancellationToken ct)
    {
        var start = new ProcessStartInfo(command.File) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in command.Args)
        {
            start.ArgumentList.Add(arg);
        }

        start.ArgumentList.Add(id);
        start.Environment["SENTINEL_URL"] = baseUrl;
        start.Environment["SENTINEL_TOKEN"] = SentinelApiFactory.PipelineToken;
        start.Environment["GATE_TIMEOUT_SECONDS"] = "3";
        start.Environment["GATE_POLL_SECONDS"] = "1";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }

    private static int Run(string file, string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            return process.WaitForExit(15_000) ? process.ExitCode : -1;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1;
        }
    }

    private sealed record ReportBody(string serviceId, string environment, string version, string commitSha, string imageTag, string type,
        long? pipelineRunId, string? remediationId);

    private static ReportBody Report(Guid? remediation, long runId) =>
        new("payments-api", "staging", "1.4.3", "9c41e2d", "ghcr.io/acme/payments-api:1.4.3-9c41e2d", "Fix", runId, remediation?.ToString());

    private static HttpClient PipelineClient(SentinelApiFactory api)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.PipelineToken);
        return client;
    }

    internal sealed record Seed(Guid Service, Guid Staging, Guid Production, Guid Incident, Guid Remediation);

    internal static async Task<Seed> SeedAsync(string cs, CancellationToken ct)
    {
        var incident = await SchemaTests.SeedIncidentAsync(cs, ct);
        await using var db = PostgresFixture.CreateContext(cs);
        var staging = new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = incident.ServiceId, Name = "staging", BaseUrl = "http://payments-staging:8080" };
        var production = new ServiceEnvironment { Id = Guid.NewGuid(), ServiceId = incident.ServiceId, Name = "production", BaseUrl = "http://payments-prod:8080", RequiresApproval = true };
        var remediation = new Remediation
        {
            Id = Guid.NewGuid(), IncidentId = incident.Id, Kind = RemediationKind.CodePatch, Status = RemediationStatus.PullRequestOpened,
            BranchName = "sentinel/fix-" + incident.Key, Diff = "diff", CreatedAt = Now,
        };
        db.Environments.AddRange(staging, production);
        db.Remediations.Add(remediation);
        await db.SaveChangesAsync(ct);
        return new Seed(incident.ServiceId, staging.Id, production.Id, incident.Id, remediation.Id);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        response.IsSuccessStatusCode.ShouldBeTrue(text);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static async Task<long> CountAsync(string cs, string sql, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
