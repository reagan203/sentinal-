using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence.Entities;
using Sentinel.Infrastructure.Settings;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Api;

/// <summary>PL-25: the settings API against the real host and Postgres, and saved settings taking effect at the next start.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Id", "PL-T44")]
public sealed class SettingsApiTests(PostgresFixture postgres)
{
    private const string Route = "/api/v1/settings";

    [Fact]
    public async Task Get_ViewerOrAnonymous_IsRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var anonymous = api.CreateClient();
        using var viewer = api.CreateClientAs(UserRole.Viewer);

        (await anonymous.GetAsync(Route, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.GetAsync(Route, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PatchAsync(viewer, ct, ("telemetry.mode", "Real"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_Approver_NeverContainsASecret()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClientAs(UserRole.Approver);

        var text = await client.GetStringAsync(Route, ct);

        foreach (var secret in new[] { SentinelApiFactory.JwtKey, SentinelApiFactory.PipelineToken, SentinelApiFactory.CollectorToken, SentinelApiFactory.SeedPassword })
        {
            text.ShouldNotContain(secret);
        }

        using var doc = JsonDocument.Parse(text);
        Secret(doc, "auth.jwtKey").ShouldBe("Set");
        Secret(doc, "github.webhookSecret").ShouldBe("Missing");
        Secret(doc, "llm.geminiKey").ShouldBe("Unknown"); // only the worker can tell, and there is none
    }

    [Fact]
    public async Task Patch_SavedValue_WinsOverTheEnvironmentAfterARestartAndCanBeTakenBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        var environment = new Dictionary<string, string?> { ["Sentinel:Auth:RegistrationEnabled"] = "true", ["Sentinel:Auth:RegistrationEmailDomains:0"] = "old.test" };
        await using (var first = new SentinelApiFactory(cs, environment))
        {
            using var client = first.CreateClientAs(UserRole.Approver);
            using var saved = await PatchAsync(client, ct, ("auth.registrationEmailDomains", " acme.test,  Example.com "));
            saved.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var doc = await JsonAsync(saved, ct);
            var domains = Setting(doc, "auth.registrationEmailDomains");
            domains.GetProperty("value").GetString().ShouldBe("acme.test, Example.com");
            domains.GetProperty("runningValue").GetString().ShouldBe("old.test");
            domains.GetProperty("restartRequired").GetBoolean().ShouldBeTrue();
            domains.GetProperty("updatedBy").GetString().ShouldBe("Test Approver");
            Host(doc, "Api").GetProperty("restartRequired").GetBoolean().ShouldBeTrue();
            (await RegisterAsync(client, "a@acme.test", ct)).ShouldNotBe(HttpStatusCode.Created);
        }

        await using (var second = new SentinelApiFactory(cs, environment))
        {
            using var client = second.CreateClientAs(UserRole.Approver);
            (await RegisterAsync(client, "a@acme.test", ct)).ShouldBe(HttpStatusCode.Created);
            (await RegisterAsync(client, "b@old.test", ct)).ShouldNotBe(HttpStatusCode.Created);
            using var current = JsonDocument.Parse(await client.GetStringAsync(Route, ct));
            Setting(current, "auth.registrationEmailDomains").GetProperty("restartRequired").GetBoolean().ShouldBeFalse();

            using var reset = await JsonAsync(await PatchAsync(client, ct, ("auth.registrationEmailDomains", null)), ct);
            Setting(reset, "auth.registrationEmailDomains").GetProperty("value").GetString().ShouldBe("old.test");
            Setting(reset, "auth.registrationEmailDomains").GetProperty("saved").GetBoolean().ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData("telemetry.mode", "Sometimes")]
    [InlineData("prometheus.url", "file:///etc/passwd")]
    [InlineData("prometheus.url", "http://user:pass@prometheus:9090")]
    [InlineData("sandbox.memoryMb", "4096")]
    [InlineData("github.repository", "no-owner")]
    [InlineData("llm.geminiModel", "../../other")]
    [InlineData("auth.registrationEnabled", "maybe")]
    [InlineData("SENTINEL_JWT_KEY", "anything")]
    [InlineData("Sentinel:Anthropic:cfgEndpoint", "https://evil.test")]
    public async Task Patch_ValueOrKeyNotAllowed_400NamesItAndSavesNothing(string key, string value)
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateClientAs(UserRole.Approver);

        using var response = await PatchAsync(client, ct, ("auth.registrationEnabled2", null), (key, value));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var doc = await JsonAsync(response, ct);
        doc.RootElement.GetProperty("errors").EnumerateObject().Select(e => e.Name).ShouldContain(key);
        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Settings.AnyAsync(ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Patch_RealAdapterWithoutItsCredentials_IsRefusedUntilTheWorkerHasThem()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateClientAs(UserRole.Approver);

        (await ErrorAsync(client, "llm.mode", "Real", ct)).ShouldContain("has not reported");

        await ReportWorkerAsync(cs, ct, secrets: new() { ["llm.anthropicKey"] = true }, docker: "Degraded");
        (await ErrorAsync(client, "llm.mode", "Real", ct)).ShouldContain("GEMINI_API_KEY");
        (await ErrorAsync(client, "pipeline.mode", "Real", ct)).ShouldContain("default repository");
        (await ErrorAsync(client, "repository.mode", "Real", ct)).ShouldContain("sign in to GitHub");
        (await ErrorAsync(client, "sandbox.mode", "Real", ct)).ShouldContain("Docker");

        // Together with the provider whose key is there, it is fine; taking that provider away again is not.
        (await PatchAsync(client, ct, ("llm.mode", "Real"), ("llm.provider", "Anthropic"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var back = await PatchAsync(client, ct, ("llm.provider", null));
        back.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await ReportWorkerAsync(cs, ct, secrets: new() { ["github.privateKey"] = true }, docker: "Healthy");
        (await PatchAsync(client, ct, ("sandbox.mode", "Real"), ("pipeline.mode", "Real"), ("repository.mode", "Real"),
            ("github.repository", "acme/payments"), ("github.appId", "12"), ("github.installationId", "34"))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reporter_Report_IsShownWithChecksAndOnline()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClientAs(UserRole.Approver);

        await api.Services.GetServices<IHostedService>().OfType<SettingsReporter>().Single().ReportAsync(ct);

        using var doc = JsonDocument.Parse(await client.GetStringAsync(Route, ct));
        var host = Host(doc, "Api");
        host.GetProperty("online").GetBoolean().ShouldBeTrue();
        host.GetProperty("restartRequired").GetBoolean().ShouldBeFalse();
        host.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ShouldContain("postgres");
        Host(doc, "Worker").GetProperty("online").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task AddSavedSettings_Worker_TakesItsOwnSettingsAndNotTheApis()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SaveAsync(cs, ct, ("sandbox.mode", "Real"), ("sandbox.timeoutSeconds", "90"), ("auth.registrationEnabled", "false"), ("llm.mode", "nonsense"));

        var builder = Builder(cs);
        var running = await builder.AddSavedSettingsAsync(SettingHost.Worker, ct);

        builder.Configuration["Sentinel:Adapters:Sandbox"].ShouldBe("Real");
        builder.Configuration["Sentinel:Adapters:Workspace"].ShouldBe("Real");
        builder.Configuration.GetValue<TimeSpan>("Sentinel:Sandbox:RunTimeout").ShouldBe(TimeSpan.FromSeconds(90));
        builder.Configuration["Sentinel:Auth:RegistrationEnabled"].ShouldBeNull();
        builder.Configuration["Sentinel:Adapters:Llm"].ShouldBeNull(); // a value that is not allowed cannot stop the worker
        running.Base["sandbox.mode"].ShouldBe("Fake");
        running.Running["sandbox.mode"].ShouldBe("Real");

        var ignoring = Builder(cs, ("Sentinel:Settings:Enabled", "false"));
        (await ignoring.AddSavedSettingsAsync(SettingHost.Worker, ct)).Running["sandbox.mode"].ShouldBe("Fake");
    }

    [Fact]
    public async Task AddSavedSettings_BeforeTheFirstMigration_StartsWithTheEnvironment()
    {
        var running = await Builder(await postgres.CreateDatabaseAsync()).AddSavedSettingsAsync(SettingHost.Worker, TestContext.Current.CancellationToken);

        running.LoadError.ShouldBeNull();
        running.Running.ShouldBe(running.Base);
    }

    [Fact]
    public async Task AddSavedSettings_DatabaseDown_WorkerStopsAndApiClosesSignUp()
    {
        var ct = TestContext.Current.CancellationToken;
        const string down = "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=x;Timeout=2";

        await Should.ThrowAsync<InvalidOperationException>(() => Builder(down).AddSavedSettingsAsync(SettingHost.Worker, ct));
        var api = await Builder(down).AddSavedSettingsAsync(SettingHost.Api, ct);

        api.LoadError.ShouldNotBeNull();
        api.Running["auth.registrationEnabled"].ShouldBe("false");
    }

    private static HostApplicationBuilder Builder(string connection, params (string Key, string Value)[] settings)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(null);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sentinel"] = connection, ["Sentinel:Settings:LoadTimeout"] = "00:00:00",
        });
        builder.Configuration.AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)));
        return builder;
    }

    private static async Task SaveAsync(string cs, CancellationToken ct, params (string Key, string Value)[] values)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        db.Settings.AddRange(values.Select(v => new SavedSetting { Key = v.Key, Value = v.Value, UpdatedAt = DateTimeOffset.UtcNow }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What a worker with these secrets would have written.</summary>
    private static async Task ReportWorkerAsync(string cs, CancellationToken ct, Dictionary<string, bool> secrets, string docker)
    {
        var values = SettingsCatalog.For(SettingHost.Worker).ToDictionary(d => d.Key, d => d.Default);
        var report = JsonSerializer.Serialize(new HostReportBody(values, values, secrets, [new("docker", docker, null)]), JsonSerializerOptions.Web);
        await using var db = PostgresFixture.CreateContext(cs);
        await db.HostReports.Where(h => h.Host == "Worker").ExecuteDeleteAsync(ct);
        db.HostReports.Add(new HostReport { Host = "Worker", StartedAt = DateTimeOffset.UtcNow, ReportedAt = DateTimeOffset.UtcNow, Report = report });
        await db.SaveChangesAsync(ct);
    }

    private static Task<HttpResponseMessage> PatchAsync(HttpClient client, CancellationToken ct, params (string Key, string? Value)[] changes) =>
        client.PatchAsJsonAsync(Route, new { changes = changes.Select(c => new { key = c.Key, value = c.Value }) }, ct);

    private static async Task<string> ErrorAsync(HttpClient client, string key, string value, CancellationToken ct)
    {
        using var response = await PatchAsync(client, ct, (key, value));
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var doc = await JsonAsync(response, ct);
        return doc.RootElement.GetProperty("errors").GetProperty(key)[0].GetString()!;
    }

    private static async Task<HttpStatusCode> RegisterAsync(HttpClient client, string email, CancellationToken ct) =>
        (await client.PostAsJsonAsync("/api/v1/auth/register", new { name = "N", email, password = "first-password" }, ct)).StatusCode;

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

    private static JsonElement Setting(JsonDocument doc, string key) =>
        doc.RootElement.GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("key").GetString() == key);

    private static string? Secret(JsonDocument doc, string key) =>
        doc.RootElement.GetProperty("secrets").EnumerateArray().Single(s => s.GetProperty("key").GetString() == key).GetProperty("state").GetString();

    private static JsonElement Host(JsonDocument doc, string name) =>
        doc.RootElement.GetProperty("hosts").EnumerateArray().Single(h => h.GetProperty("name").GetString() == name);
}
