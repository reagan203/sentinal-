using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Auth;

[Collection(PostgresCollection.Name)]
public sealed class AuthTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Id", "PL-T16")]
    [Trait("Category", "Integration")]
    public async Task Login_SeededUsers_IssueJwtWithRoleAndWrongPasswordIs401()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await SeededAsync(ct));
        using var http = api.CreateClient();

        foreach (var (email, role) in new[] { (DemoSeeder.ApproverEmail, "Approver"), (DemoSeeder.ViewerEmail, "Viewer") })
        {
            using var response = await http.PostAsJsonAsync("/api/v1/auth/login", new { email, password = SentinelApiFactory.SeedPassword }, ct);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            body.GetProperty("user").GetProperty("role").GetString().ShouldBe(role);
            body.GetProperty("expiresAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(7));

            var jwt = new JsonWebToken(body.GetProperty("accessToken").GetString());
            jwt.Issuer.ShouldBe("sentinel");
            jwt.Audiences.ShouldContain("sentinel-web");
            jwt.Alg.ShouldBe("HS256");
            jwt.GetClaim("role").Value.ShouldBe(role);
            jwt.GetClaim("email").Value.ShouldBe(email);

            using var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
            me.Headers.Authorization = new("Bearer", jwt.EncodedToken);
            using var meResponse = await http.SendAsync(me, ct);
            meResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await meResponse.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("email").GetString().ShouldBe(email);
        }

        foreach (var (email, password) in new[] { (DemoSeeder.ViewerEmail, "wrong-password"), ("nobody@acme.test", SentinelApiFactory.SeedPassword) })
        {
            using var response = await http.PostAsJsonAsync("/api/v1/auth/login", new { email, password }, ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
            (await response.Content.ReadAsStringAsync(ct)).ShouldContain("Invalid email or password.");
        }
    }

    [Fact]
    [Trait("Id", "PL-T17")]
    [Trait("Category", "Integration")]
    public async Task EveryWriteEndpoint_ViewerGets403_AnonymousGets401()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var viewer = api.CreateClientAs(UserRole.Viewer);
        using var anonymous = api.CreateClient();

        var writes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Methods: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(x => x.Methods.Any(m => m is "POST" or "PUT" or "PATCH" or "DELETE"))
            // Anonymous routes and routes with their own token scheme (ingest, pipeline) are excluded by design.
            .Where(x => x.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Where(x => !x.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => !string.IsNullOrEmpty(a.AuthenticationSchemes)))
            .Where(x => !x.Endpoint.RoutePattern.RawText!.StartsWith("/hubs", StringComparison.Ordinal))
            .ToList();
        writes.Count.ShouldBeGreaterThanOrEqualTo(4); // projects, services, repositories, detection rule update (more as tasks land)

        foreach (var (endpoint, methods) in writes)
        {
            var url = "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
            {
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart l => l.Content,
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart => Guid.NewGuid().ToString(),
                _ => string.Empty,
            }))));
            foreach (var method in methods.Where(m => m is "POST" or "PUT" or "PATCH" or "DELETE"))
            {
                using var asViewer = new HttpRequestMessage(new HttpMethod(method), url) { Content = JsonContent.Create(new { }) };
                using var forbidden = await viewer.SendAsync(asViewer, ct);
                forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {url} as Viewer");
                forbidden.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");

                using var asAnonymous = new HttpRequestMessage(new HttpMethod(method), url) { Content = JsonContent.Create(new { }) };
                using var unauthorized = await anonymous.SendAsync(asAnonymous, ct);
                unauthorized.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {url} anonymous");
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReadsAndHub_AnonymousIs401_ViewerCanRead_HealthIsPublic()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await SeededAsync(ct));
        using var anonymous = api.CreateClient();
        using var viewer = api.CreateClientAs(UserRole.Viewer);

        (await anonymous.GetAsync("/api/v1/projects", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync("/hubs/incidents/negotiate?negotiateVersion=1", null, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.GetAsync("/api/v1/projects", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync("/api/v1/health", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync("/api/v1/version", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The pipeline token is not a general key: it is rejected on ordinary routes.
        using var pipeline = api.CreateClient();
        pipeline.DefaultRequestHeaders.Authorization = new("Bearer", SentinelApiFactory.PipelineToken);
        (await pipeline.GetAsync("/api/v1/projects", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<string> SeededAsync(CancellationToken ct)
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(cs);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SENTINEL_SEED_PASSWORD"] = SentinelApiFactory.SeedPassword }).Build();
        await DemoSeeder.SeedAsync(db, configuration, new ManualClock(), NullLogger.Instance, ct);
        return cs;
    }
}
