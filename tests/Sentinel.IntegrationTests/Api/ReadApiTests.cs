using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;
using Microsoft.Extensions.Configuration;

namespace Sentinel.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class ReadApiTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task Health_ManyEnvironmentsAtOnce_EachGetsItsOwnReadingInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(async c =>
            {
                // The first ones answer last, so a result in order of arrival would fail.
                var index = int.Parse(((string)c[0]).Split('-')[1], System.Globalization.CultureInfo.InvariantCulture);
                await Task.Delay(TimeSpan.FromMilliseconds(40 - (index * 4)), ct);
                return (IReadOnlyList<MetricPoint>)[new MetricPoint((DateTimeOffset)c[3], index, new Dictionary<string, string>())];
            });
        var sut = new ServiceTelemetryQueries(PostgresFixture.CreateFactory(cs), telemetry, new ManualClock());
        var targets = Enumerable.Range(0, 10).Select(i => (Guid.NewGuid(), $"service-{i}", i % 2 == 0 ? EnvironmentNames.Staging : EnvironmentNames.Production)).ToList();

        var health = await sut.HealthAsync(targets, ct);

        health.Select(h => h.ServiceId).ShouldBe(targets.Select(t => t.Item1));
        health.Select(h => h.Environment).ShouldBe(targets.Select(t => t.Item3));
        health.Select(h => h.RequestRate).ShouldBe(Enumerable.Range(0, 10).Select(i => (double)i));
    }

    [Fact]
    [Trait("Id", "PL-T12")]
    [Trait("Category", "Integration")]
    public async Task ListIncidents_25SeededWithFilters_PagesAndFiltersCorrectly()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            for (var i = 0; i < 25; i++)
            {
                db.Incidents.Add(new Incident
                {
                    Id = Guid.NewGuid(), Key = $"INC-{2000 + i}", ServiceId = DemoSeeder.ServiceId, Title = $"incident {i}",
                    Severity = i % 5 == 0 ? Severity.Critical : Severity.Medium,
                    State = i % 2 == 0 ? IncidentState.Resolved : IncidentState.Investigating,
                    Fingerprint = "payments-api:ErrorRate", StartedAt = T0.AddMinutes(i),
                });
            }

            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);

        var page1 = await GetJson(http, "/api/v1/incidents?page=1&pageSize=10", ct);
        page1.GetProperty("total").GetInt64().ShouldBe(25);
        page1.GetProperty("page").GetInt32().ShouldBe(1);
        page1.GetProperty("pageSize").GetInt32().ShouldBe(10);
        var keys1 = page1.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();
        keys1.Count.ShouldBe(10);
        keys1[0].ShouldBe("INC-2024"); // newest first
        page1.GetProperty("items")[0].GetProperty("serviceName").GetString().ShouldBe("payments-api");

        var page3 = await GetJson(http, "/api/v1/incidents?page=3&pageSize=10", ct);
        page3.GetProperty("items").GetArrayLength().ShouldBe(5);

        var resolved = await GetJson(http, "/api/v1/incidents?status=Resolved&pageSize=100", ct);
        resolved.GetProperty("total").GetInt64().ShouldBe(13);
        resolved.GetProperty("items").EnumerateArray().ShouldAllBe(i => i.GetProperty("state").GetString() == "Resolved");

        var critical = await GetJson(http, "/api/v1/incidents?severity=Critical&status=Resolved", ct);
        critical.GetProperty("total").GetInt64().ShouldBe(3); // i = 0, 10, 20

        foreach (var bad in new[] { "pageSize=101", "page=0", "status=Exploded", "severity=9" })
        {
            using var response = await http.GetAsync($"/api/v1/incidents?{bad}", ct);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, bad);
            response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        }
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task IncidentOverview_MoreIncidentsThanOnePage_CountsThemAllAndListsTheNewest()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            for (var i = 0; i < 130; i++)
            {
                db.Incidents.Add(new Incident
                {
                    Id = Guid.NewGuid(), Key = $"INC-{2000 + i}", ServiceId = DemoSeeder.ServiceId, Title = $"incident {i}",
                    Severity = i % 5 == 0 ? Severity.Critical : Severity.Medium,
                    State = i % 2 == 0 ? IncidentState.Resolved : IncidentState.Investigating,
                    Fingerprint = "payments-api:ErrorRate", StartedAt = T0.AddMinutes(i),
                });
            }

            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);

        var overview = await GetJson(http, "/api/v1/incidents/overview", ct);

        overview.GetProperty("counts").EnumerateArray()
            .Select(c => (c.GetProperty("state").GetString(), c.GetProperty("severity").GetString(), c.GetProperty("count").GetInt64()))
            .ShouldBe([("Investigating", "Medium", 52), ("Investigating", "Critical", 13), ("Resolved", "Medium", 52), ("Resolved", "Critical", 13)]);
        var recent = overview.GetProperty("recent").EnumerateArray().ToList();
        recent.Select(i => i.GetProperty("key").GetString()).ShouldBe(["INC-2129", "INC-2128", "INC-2127", "INC-2126", "INC-2125"]);
        recent[0].GetProperty("serviceName").GetString().ShouldBe("payments-api");
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task IncidentOverview_NoIncidentsOrNotSignedIn_EmptyOr401()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await SeededDatabaseAsync(ct));
        using var viewer = api.CreateClientAs(UserRole.Viewer);
        using var anonymous = api.CreateClient();

        var overview = await GetJson(viewer, "/api/v1/incidents/overview", ct);
        using var refused = await anonymous.GetAsync("/api/v1/incidents/overview", ct);

        overview.GetProperty("counts").GetArrayLength().ShouldBe(0);
        overview.GetProperty("recent").GetArrayLength().ShouldBe(0);
        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [Trait("Id", "PL-22")]
    [Trait("Category", "Integration")]
    [InlineData("status=Resolved&status=Closed", "INC-3001,INC-3002")]
    [InlineData("q=PAYMENTS", "INC-3001,INC-3003")]
    [InlineData("q=inc-3002", "INC-3002")]
    [InlineData("q=100%25", "INC-3002")] // % is a character here, not a wildcard
    [InlineData("q=a_b", "INC-3003")] // so is _
    [InlineData("q=%5C", "INC-3003")] // and so is a backslash
    [InlineData("q=payments&status=Resolved", "INC-3001")]
    [InlineData("serviceId=5e000000-0000-4000-8000-00000000dead", "")]
    public async Task ListIncidents_SearchAndSeveralStates_ReturnsOnlyMatches(string query, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            (string Key, string Title, IncidentState State)[] rows =
            [
                ("INC-3001", "Payments latency", IncidentState.Resolved),
                ("INC-3002", "Checkout fails 100% of the time", IncidentState.Closed),
                ("INC-3003", @"payments a_b C:\tmp", IncidentState.Investigating),
                ("INC-3004", "Checkout 1000 axb", IncidentState.Escalated),
            ];
            db.Incidents.AddRange(rows.Select(r => new Incident
            {
                Id = Guid.NewGuid(), Key = r.Key, ServiceId = DemoSeeder.ServiceId, Title = r.Title, Severity = Severity.Medium, State = r.State,
                Fingerprint = r.Key, StartedAt = T0,
            }));
            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);

        var page = await GetJson(http, $"/api/v1/incidents?{query}", ct);

        string.Join(',', page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).Order()).ShouldBe(expected);
    }

    [Fact]
    [Trait("Id", "PL-T13")]
    [Trait("Category", "Integration")]
    public async Task GetEvidence_ByKeyAndId_ReturnsSourceToolCallIdAndJsonContent()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        var incident = await AddIncidentAsync(cs, "INC-1042", ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            db.Evidence.Add(new EvidenceItem(Guid.NewGuid(), incident, EvidenceType.Log, "postgres:TelemetryLogs", "toolu_01A4",
                """{"query":"connection pool has been exhausted","count":312}""", T0.AddSeconds(30)));
            db.Evidence.Add(new EvidenceItem(Guid.NewGuid(), incident, EvidenceType.Metric, "prometheus", "toolu_01A1",
                """{"metric":"pool_usage_pct","value":100}""", T0.AddSeconds(10)));
            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);

        foreach (var id in new[] { "INC-1042", "inc-1042", incident.ToString() })
        {
            var evidence = await GetJson(http, $"/api/v1/incidents/{id}/evidence", ct);
            evidence.GetArrayLength().ShouldBe(2);
            evidence[0].GetProperty("source").GetString().ShouldBe("prometheus");
            evidence[0].GetProperty("toolCallId").GetString().ShouldBe("toolu_01A1");
            evidence[0].GetProperty("type").GetString().ShouldBe("Metric");
            evidence[1].GetProperty("toolCallId").GetString().ShouldBe("toolu_01A4");
            evidence[1].GetProperty("content").GetProperty("count").GetInt32().ShouldBe(312);
        }

        var detail = await GetJson(http, "/api/v1/incidents/INC-1042", ct);
        detail.GetProperty("evidenceCount").GetInt32().ShouldBe(2);
    }

    [Theory]
    [InlineData("/api/v1/incidents/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/incidents/INC-9999")]
    [InlineData("/api/v1/incidents/INC-9999/timeline")]
    [InlineData("/api/v1/incidents/INC-9999/evidence")]
    [InlineData("/api/v1/incidents/INC-9999/report")]
    [InlineData("/api/v1/projects/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/services/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/services/00000000-0000-0000-0000-000000000000/health")]
    [InlineData("/api/v1/repositories/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/remediations/00000000-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/remediations/00000000-0000-0000-0000-000000000000/diff")]
    [Trait("Id", "PL-T14")]
    [Trait("Category", "Integration")]
    public async Task Get_UnknownId_Returns404ProblemJson(string url)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await SharedSeededAsync(ct));
        using var http = api.CreateClientAs(UserRole.Viewer);

        using var response = await http.GetAsync(url, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        problem.RootElement.GetProperty("status").GetInt32().ShouldBe(404);
        problem.RootElement.GetProperty("title").GetString().ShouldNotBeNullOrEmpty();
        problem.RootElement.TryGetProperty("traceId", out _).ShouldBeTrue();
        problem.RootElement.ToString().ShouldNotContain("   at ");
    }

    [Fact]
    [Trait("Id", "PL-T15")]
    [Trait("Category", "Integration")]
    public async Task Timeline_AfterSequence10_ReturnsOnly11OnwardsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        var incident = await AddIncidentAsync(cs, "INC-1042", ct);
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            // Inserted out of order on purpose: the API must order by sequence.
            foreach (var seq in Enumerable.Range(1, 15).Reverse())
            {
                db.IncidentEvents.Add(new IncidentEvent { IncidentId = incident, Sequence = seq, Type = "IncidentStateChanged", Payload = $$"""{"n":{{seq}}}""", CreatedAt = T0.AddSeconds(seq) });
            }

            await db.SaveChangesAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);

        var all = await GetJson(http, "/api/v1/incidents/INC-1042/timeline", ct);
        all.EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64()).ShouldBe(Enumerable.Range(1, 15).Select(i => (long)i));
        all[0].GetProperty("incidentKey").GetString().ShouldBe("INC-1042");
        all[0].GetProperty("payload").GetProperty("n").GetInt32().ShouldBe(1);

        var after = await GetJson(http, "/api/v1/incidents/INC-1042/timeline?afterSequence=10", ct);
        after.EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64()).ShouldBe([11L, 12, 13, 14, 15]);

        using var bad = await http.GetAsync("/api/v1/incidents/INC-1042/timeline?afterSequence=-1", ct);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Seed_RunTwice_IsIdempotentAndCatalogIsReadable()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededDatabaseAsync(ct);
        await SeedAsync(cs, ct); // second run

        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Viewer);
        var projects = await GetJson(http, "/api/v1/projects", ct);
        projects.GetProperty("total").GetInt64().ShouldBe(1);
        var project = await GetJson(http, $"/api/v1/projects/{DemoSeeder.ProjectId}", ct);
        project.GetProperty("name").GetString().ShouldBe("Acme Payments");
        var service = project.GetProperty("services")[0];
        service.GetProperty("name").GetString().ShouldBe("payments-api");
        service.GetProperty("environments").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ShouldBe(["staging", "production"]);
        project.GetProperty("repositories").GetArrayLength().ShouldBe(1);
        var rules = await GetJson(http, $"/api/v1/services/{DemoSeeder.ServiceId}/detection-rules", ct);
        rules.EnumerateArray().Select(r => r.GetProperty("kind").GetString()).ShouldBe(["ErrorRate", "LatencyP95", "PoolUsage"]);

        // Health reads the fixture telemetry (Fake adapter) and says so.
        var health = await GetJson(http, $"/api/v1/services/{DemoSeeder.ServiceId}/health", ct);
        health.GetProperty("simulated").GetBoolean().ShouldBeTrue();
        health.GetProperty("status").GetString().ShouldBe("Critical");

        // The verdict follows the service's own rules: with none enabled, nothing can fire.
        using var approver = api.CreateClientAs(UserRole.Approver);
        foreach (var rule in rules.EnumerateArray())
        {
            using var updated = await approver.PutAsJsonAsync(
                $"/api/v1/services/{DemoSeeder.ServiceId}/detection-rules/{rule.GetProperty("id").GetGuid()}", new { enabled = false }, ct);
            updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        health = await GetJson(http, $"/api/v1/services/{DemoSeeder.ServiceId}/health", ct);
        health.GetProperty("status").GetString().ShouldBe("Degraded");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RegisterProjectServiceAndRepository_ValidAndInvalidBodies_Return201Or400()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var http = api.CreateClientAs(UserRole.Approver);

        using var created = await http.PostAsJsonAsync("/api/v1/projects", new { name = "Beta" }, ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var projectId = (await created.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();

        using var service = await http.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new
        {
            name = "orders-api", language = "C#",
            environments = new[] { new { name = "staging", baseUrl = "http://localhost:6101", requiresApproval = false } },
        }, ct);
        service.StatusCode.ShouldBe(HttpStatusCode.Created);
        service.Headers.Location.ShouldNotBeNull();

        using var repo = await http.PostAsJsonAsync($"/api/v1/projects/{projectId}/repositories", new { owner = "acme", name = "orders" }, ct);
        repo.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var badEnv = await http.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new
        {
            name = "x", language = "C#", environments = new[] { new { name = "qa", baseUrl = "nope", requiresApproval = false } },
        }, ct);
        badEnv.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badEnv.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("errors").EnumerateObject().Count().ShouldBeGreaterThanOrEqualTo(2);

        using var empty = await http.PostAsJsonAsync("/api/v1/projects", new { name = "" }, ct);
        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var missing = await http.PostAsJsonAsync($"/api/v1/projects/{Guid.NewGuid()}/repositories", new { owner = "a", name = "b" }, ct);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task ServiceLifecycle_WatchedFromTheStartEditableAndUnique()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var http = api.CreateClientAs(UserRole.Approver);
        async Task<JsonElement> Read(HttpResponseMessage r, HttpStatusCode expected)
        {
            r.StatusCode.ShouldBe(expected, await r.Content.ReadAsStringAsync(ct));
            return await r.Content.ReadFromJsonAsync<JsonElement>(ct);
        }

        var project = (await Read(await http.PostAsJsonAsync("/api/v1/projects", new { name = "Beta" }, ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var other = (await Read(await http.PostAsJsonAsync("/api/v1/projects", new { name = "Gamma" }, ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var repo = (await Read(await http.PostAsJsonAsync($"/api/v1/projects/{project}/repositories", new { owner = "acme", name = "orders" }, ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Read(await http.PostAsJsonAsync($"/api/v1/projects/{project}/repositories", new { owner = "Acme", name = "Orders " }, ct), HttpStatusCode.Conflict);

        var staging = new { name = "staging", baseUrl = "http://localhost:6101", requiresApproval = false };
        var service = await Read(await http.PostAsJsonAsync($"/api/v1/projects/{project}/services", new { name = "orders-api ", language = "C#", environments = new[] { staging } }, ct), HttpStatusCode.Created);
        var id = service.GetProperty("id").GetGuid();
        service.GetProperty("repositoryId").ValueKind.ShouldBe(JsonValueKind.Null);
        await Read(await http.PostAsJsonAsync($"/api/v1/projects/{other}/services", new { name = " orders-api", language = "C#" }, ct), HttpStatusCode.Conflict);

        var rules = await GetJson(http, $"/api/v1/services/{id}/detection-rules", ct);
        rules.EnumerateArray().Select(r => r.GetProperty("kind").GetString()).ShouldBe(["ErrorRate", "LatencyP95", "PoolUsage"], ignoreOrder: true);
        rules.EnumerateArray().ShouldAllBe(r => r.GetProperty("enabled").GetBoolean());

        // It has sent nothing yet, which is not the same as healthy.
        (await GetJson(http, $"/api/v1/services/{id}/health", ct)).GetProperty("status").GetString().ShouldBe("Unknown");
        (await GetJson(http, "/api/v1/environments", ct))[0].GetProperty("health").GetString().ShouldBe("Unknown");

        var updated = await Read(await http.PatchAsJsonAsync($"/api/v1/services/{id}", new
        {
            repositoryId = repo,
            environments = new[] { new { name = "staging", baseUrl = "http://localhost:7101", requiresApproval = true }, new { name = "production", baseUrl = "https://orders.test", requiresApproval = true } },
        }, ct), HttpStatusCode.OK);
        updated.GetProperty("language").GetString().ShouldBe("C#");
        updated.GetProperty("repositoryId").GetGuid().ShouldBe(repo);
        updated.GetProperty("environments").EnumerateArray().Select(e => (e.GetProperty("name").GetString(), e.GetProperty("baseUrl").GetString()))
            .ShouldBe([("staging", "http://localhost:7101"), ("production", "https://orders.test")]);
        await Read(await http.PatchAsJsonAsync($"/api/v1/services/{id}", new { }, ct), HttpStatusCode.BadRequest);
        await Read(await http.PatchAsJsonAsync($"/api/v1/services/{id}", new { repositoryId = Guid.NewGuid() }, ct), HttpStatusCode.NotFound);
        await Read(await http.PatchAsJsonAsync($"/api/v1/services/{id}", new { environments = new[] { new { name = "staging", baseUrl = "file:///etc", requiresApproval = false } } }, ct), HttpStatusCode.BadRequest);

        (await http.DeleteAsync($"/api/v1/repositories/{repo}", ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await http.DeleteAsync($"/api/v1/repositories/{repo}", ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetJson(http, $"/api/v1/services/{id}", ct)).GetProperty("repositoryId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task ServiceDelivery_SetChangedAndCleared_SaysWhatIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Approver);
        async Task<JsonElement> Read(HttpResponseMessage r, HttpStatusCode expected)
        {
            r.StatusCode.ShouldBe(expected, await r.Content.ReadAsStringAsync(ct));
            return await r.Content.ReadFromJsonAsync<JsonElement>(ct);
        }

        static string?[] Missing(JsonElement service) => [.. service.GetProperty("delivery").GetProperty("missing").EnumerateArray().Select(m => m.GetString())];

        var project = (await Read(await http.PostAsJsonAsync("/api/v1/projects", new { name = "Beta" }, ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var created = await Read(await http.PostAsJsonAsync($"/api/v1/projects/{project}/services", new { name = "orders-api", language = "Go" }, ct), HttpStatusCode.Created);
        var url = $"/api/v1/services/{created.GetProperty("id").GetGuid()}";
        Missing(created).ShouldBe(["code folder", "folders a fix may change", "sandbox image", "CI workflow", "deployment workflow"]);

        var delivery = new
        {
            codePath = " services/orders ", patchFolders = new[] { "app", "specs" }, sandboxImage = "sentinel-sandbox-orders:current",
            ciWorkflow = "orders-ci", cdWorkflow = "orders-cd", rollbackWorkflow = "orders-rollback.yml",
        };
        var set = await Read(await http.PatchAsJsonAsync(url, new { delivery }, ct), HttpStatusCode.OK);
        Missing(set).ShouldBeEmpty();
        set.GetProperty("delivery").GetProperty("codePath").GetString().ShouldBe("services/orders");
        set.GetProperty("delivery").GetProperty("databaseConnectionName").ValueKind.ShouldBe(JsonValueKind.Null);

        // Another change leaves it alone; the orchestrator sees what was stored.
        Missing(await Read(await http.PatchAsJsonAsync(url, new { language = "C#" }, ct), HttpStatusCode.OK)).ShouldBeEmpty();
        var directory = new Sentinel.Worker.Orchestration.EfServiceDirectory(api.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<SentinelDbContext>>());
        var seen = await directory.GetAsync(created.GetProperty("id").GetGuid(), ct);
        seen.Project!.AllowedRoots.ShouldBe(["services/orders/app/", "services/orders/specs/"]);
        seen.Delivery!.CdWorkflow.ShouldBe("orders-cd");

        Missing(await Read(await http.PatchAsJsonAsync(url, new { delivery = new { delivery.codePath, delivery.patchFolders, sandboxImage = "", delivery.ciWorkflow, delivery.cdWorkflow } }, ct), HttpStatusCode.OK))
            .ShouldBe(["sandbox image"]);
    }

    [Theory]
    [InlineData("{\"codePath\":\"../other\"}", "codePath")]
    [InlineData("{\"codePath\":\"/etc\"}", "codePath")]
    [InlineData("{\"patchFolders\":[\"src\",\".github\"]}", "patchFolders")]
    [InlineData("{\"patchFolders\":[\".\"]}", "patchFolders")]
    [InlineData("{\"patchFolders\":[null]}", "patchFolders")]
    [InlineData("{\"sandboxImage\":\"docker.io/library/alpine\"}", "sandboxImage")]
    [InlineData("{\"databaseConnectionName\":\"A B\"}", "databaseConnectionName")]
    [InlineData("{\"rollbackWorkflow\":\"payments-rollback\"}", "rollbackWorkflow")]
    [InlineData("{\"rollbackWorkflow\":\"../x.yml\"}", "rollbackWorkflow")]
    [InlineData("{\"ciWorkflow\":\"one\",\"cdWorkflow\":\"One\"}", "cdWorkflow")]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task ServiceDelivery_UnsafeOrUnusableValue_400NamesTheField(string delivery, string field)
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        using var http = api.CreateClientAs(UserRole.Approver);

        using var body = new StringContent($"{{\"delivery\":{delivery}}}", System.Text.Encoding.UTF8, "application/json");
        var response = await http.PatchAsync($"/api/v1/services/{DemoSeeder.ServiceId}", body, ct);

        var text = await response.Content.ReadAsStringAsync(ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        text.ShouldContain(field, Case.Insensitive);
        (await GetJson(http, $"/api/v1/services/{DemoSeeder.ServiceId}", ct)).GetProperty("delivery").GetProperty("missing").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task ServiceDirectory_EachServiceGetsItsOwnNameAndRepository()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        await using var api = new SentinelApiFactory(cs);
        var catalog = api.Services.GetRequiredService<CatalogQueries>();
        var directory = new Sentinel.Worker.Orchestration.EfServiceDirectory(api.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<SentinelDbContext>>());
        var payments = await directory.GetAsync(DemoSeeder.ServiceId, ct);
        (payments.ServiceName, payments.RepositoryId).ShouldBe(("payments-api", DemoSeeder.RepositoryId.ToString()));
        payments.Environments.ShouldNotBeNull().ShouldBe(["staging", "production"], ignoreOrder: true);

        var project = await catalog.CreateProjectAsync("Orders", ct);
        var service = await catalog.CreateServiceAsync(project.Id, "orders-api", "C#", null, [], null, ct);
        var orders = await directory.GetAsync(service.Id, ct);
        (orders.ServiceName, orders.RepositoryId).ShouldBe(("orders-api", "")); // none connected: never the demo repository
        orders.Environments.ShouldNotBeNull().ShouldBeEmpty();
        var first = await catalog.ConnectRepositoryAsync(project.Id, "acme", "orders", null, null, ct);
        (await directory.GetAsync(service.Id, ct)).RepositoryId.ShouldBe(first.Id.ToString());
        var second = await catalog.ConnectRepositoryAsync(project.Id, "acme", "shared", null, null, ct);
        (await directory.GetAsync(service.Id, ct)).RepositoryId.ShouldBeEmpty(); // two and no choice: do not guess
        await catalog.UpdateServiceAsync(service.Id, null, second.Id, [], null, ct);
        (await directory.GetAsync(service.Id, ct)).RepositoryId.ShouldBe(second.Id.ToString());
    }

    [Fact]
    [Trait("Id", "PL-24")]
    [Trait("Category", "Integration")]
    public async Task Health_TelemetryStoreDown_UnknownNeverHealthy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await SharedSeededAsync(ct));
        var contexts = api.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<SentinelDbContext>>();
        var health = await new ServiceTelemetryQueries(contexts, new UnreachableTelemetry(), new ManualClock()).HealthAsync(DemoSeeder.ServiceId, "production", ct);
        health.Status.ShouldBe(HealthStatus.Unknown);
    }

    private sealed class UnreachableTelemetry : ITelemetryQuery
    {
        public Task<IReadOnlyList<MetricPoint>> GetMetricSeriesAsync(string service, string metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            throw new TelemetryUnavailableException("Prometheus is down.");

        public Task<IReadOnlyList<LogRecord>> SearchLogsAsync(string service, string? text, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TraceSummary>> GetSlowTracesAsync(string service, DateTimeOffset from, DateTimeOffset to, int limit, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private string? _shared;

    private async Task<string> SharedSeededAsync(CancellationToken ct) => _shared ??= await SeededDatabaseAsync(ct);

    private async Task<string> SeededDatabaseAsync(CancellationToken ct)
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await SeedAsync(cs, ct);
        return cs;
    }

    private static async Task SeedAsync(string cs, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        await DemoSeeder.SeedAsync(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SENTINEL_SEED_PASSWORD"] = SentinelApiFactory.SeedPassword }).Build(), new ManualClock(), NullLogger.Instance, ct);
    }

    private static async Task<Guid> AddIncidentAsync(string cs, string key, CancellationToken ct)
    {
        await using var db = PostgresFixture.CreateContext(cs);
        var incident = new Incident
        {
            Id = Guid.NewGuid(), Key = key, ServiceId = DemoSeeder.ServiceId, Title = "payments-api error rate 42.8%",
            Severity = Severity.Critical, State = IncidentState.Diagnosing, Fingerprint = "payments-api:ErrorRate", StartedAt = T0,
        };
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
        return incident.Id;
    }

    private static async Task<JsonElement> GetJson(HttpClient http, string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {await response.Content.ReadAsStringAsync(ct)}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();
    }
}
