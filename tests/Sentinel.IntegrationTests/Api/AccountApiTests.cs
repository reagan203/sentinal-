using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sentinel.Api.Http;
using Sentinel.Domain;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.IntegrationTests.Api;

/// <summary>PL-22: sign-up, password change and user roles against the real host and Postgres.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Id", "PL-22")]
public sealed class AccountApiTests(PostgresFixture postgres)
{
    private const string Register = "/api/v1/auth/register";
    private const string Login = "/api/v1/auth/login";
    private const string Password = "first-password";

    [Fact]
    public async Task Register_NewUser_201ViewerSignedInAndCanLogIn()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateClient();

        using var response = await client.PostAsJsonAsync(Register, new { name = " Nia New ", email = "Nia@Acme.test", password = Password, role = "Approver" }, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var session = await JsonAsync(response, ct);
        session.GetProperty("user").GetProperty("name").GetString().ShouldBe("Nia New");
        session.GetProperty("user").GetProperty("email").GetString().ShouldBe("nia@acme.test");
        session.GetProperty("user").GetProperty("role").GetString().ShouldBe("Viewer"); // a role in the body is ignored

        Use(client, session);
        (await client.GetAsync("/api/v1/auth/me", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/users", ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Users.SingleAsync(u => u.Email == "nia@acme.test", ct)).PasswordHash.ShouldNotContain(Password);
    }

    [Theory]
    [InlineData("", "a@acme.test", Password, "name")]
    [InlineData("A", "not-an-email", Password, "email")]
    [InlineData("A", "a@acme.test", "short", "password")]
    public async Task Register_InvalidField_400NamesTheField(string name, string email, string password, string field)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClient();

        using var response = await client.PostAsJsonAsync(Register, new { name, email, password }, ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        ErrorFields(await JsonAsync(response, ct)).ShouldBe([field], StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Register_SameEmailInParallel_OneAccountTheRest409()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var client = api.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(i =>
            client.PostAsJsonAsync(Register, new { name = $"N{i}", email = i % 2 == 0 ? "same@acme.test" : "SAME@acme.test", password = Password }, ct)));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(4);
        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Users.CountAsync(u => u.Email == "same@acme.test", ct)).ShouldBe(1);
    }

    [Fact]
    public async Task Register_TurnedOffOrForeignDomain_IsRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using (var off = new SentinelApiFactory(cs, new Dictionary<string, string?> { ["Sentinel:Auth:RegistrationEnabled"] = "false" }))
        {
            using var client = off.CreateClient();
            (await client.PostAsJsonAsync(Register, new { name = "A", email = "a@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await using var limited = new SentinelApiFactory(cs, new Dictionary<string, string?> { ["Sentinel:Auth:RegistrationEmailDomains:0"] = "acme.test" });
        using var limitedClient = limited.CreateClient();
        (await limitedClient.PostAsJsonAsync(Register, new { name = "A", email = "a@evil.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await limitedClient.PostAsJsonAsync(Register, new { name = "A", email = "a@ACME.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Register_OverTheLimitInAMinute_429WithRetryAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClient();
        for (var i = 0; i < Hardening.RegistrationsPerMinute; i++)
        {
            (await client.PostAsJsonAsync(Register, new { name = "", email = "", password = "" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var limited = await client.PostAsJsonAsync(Register, new { name = "A", email = "a@acme.test", password = Password }, ct);

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.Contains("Retry-After").ShouldBeTrue();
    }

    [Fact]
    public async Task ChangePassword_ViewerWithCurrentPassword_NewSessionOldOnesEndOnlyTheNewPasswordWorks()
    {
        const string changed = "second-password";
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var client = api.CreateClient();
        const string url = "/api/v1/auth/password";
        (await client.PostAsJsonAsync(url, new { currentPassword = Password, newPassword = changed }, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        Use(client, await JsonAsync(await client.PostAsJsonAsync(Register, new { name = "Nia", email = "nia@acme.test", password = Password }, ct), ct));

        using var wrong = await client.PostAsJsonAsync(url, new { currentPassword = "not-the-password", newPassword = changed }, ct);
        wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ErrorFields(await JsonAsync(wrong, ct)).ShouldBe(["currentPassword"], StringComparer.OrdinalIgnoreCase);
        (await client.PostAsJsonAsync(url, new { currentPassword = Password, newPassword = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var elsewhere = api.CreateClient();
        Use(elsewhere, await JsonAsync(await client.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct), ct));
        using var done = await client.PostAsJsonAsync(url, new { currentPassword = Password, newPassword = changed }, ct);
        done.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.GetAsync("/api/v1/auth/me", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // the old token, reads included
        (await elsewhere.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        Use(client, await JsonAsync(done, ct));
        (await client.GetAsync("/api/v1/auth/me", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = changed }, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Users_ApproverListsAndPromotes_NotThemselves()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var viewer = api.CreateClient();
        var registered = await JsonAsync(await viewer.PostAsJsonAsync(Register, new { name = "Nia", email = "nia@acme.test", password = Password }, ct), ct);
        var viewerId = registered.GetProperty("user").GetProperty("id").GetGuid();
        Use(viewer, registered);
        using var approver = api.CreateClientAs(UserRole.Approver);
        var approverId = (await JsonAsync(await approver.GetAsync("/api/v1/auth/me", ct), ct)).GetProperty("id").GetGuid();

        (await viewer.PatchAsJsonAsync($"/api/v1/users/{viewerId}", new { role = "Approver" }, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var listed = await approver.GetAsync("/api/v1/users?page=1&pageSize=1", ct);
        listed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var page = await JsonAsync(listed, ct);
        page.GetProperty("total").GetInt64().ShouldBe(2);
        page.GetProperty("items").GetArrayLength().ShouldBe(1);
        page.GetRawText().ShouldNotContain("passwordHash", Case.Insensitive);

        (await approver.PatchAsJsonAsync($"/api/v1/users/{approverId}", new { role = "Viewer" }, ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PatchAsJsonAsync($"/api/v1/users/{Guid.NewGuid()}", new { role = "Viewer" }, ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await approver.PatchAsJsonAsync($"/api/v1/users/{viewerId}", new { }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var promoted = await approver.PatchAsJsonAsync($"/api/v1/users/{viewerId}", new { role = "Approver" }, ct);
        promoted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(promoted, ct)).GetProperty("role").GetString().ShouldBe("Approver");

        // The new role counts from the next sign-in.
        Use(viewer, await JsonAsync(await viewer.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct), ct));
        (await viewer.GetAsync("/api/v1/users", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Users_TwoApproversDemoteEachOther_OneApproverRemains()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var api = new SentinelApiFactory(cs);
        using var a = api.CreateClientAs(UserRole.Approver);
        using var b = api.CreateClientAs(UserRole.Approver);
        var idA = (await JsonAsync(await a.GetAsync("/api/v1/auth/me", ct), ct)).GetProperty("id").GetGuid();
        var idB = (await JsonAsync(await b.GetAsync("/api/v1/auth/me", ct), ct)).GetProperty("id").GetGuid();

        var results = await Task.WhenAll(
            a.PatchAsJsonAsync($"/api/v1/users/{idB}", new { role = "Viewer" }, ct),
            b.PatchAsJsonAsync($"/api/v1/users/{idA}", new { role = "Viewer" }, ct));

        results.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        await using var db = PostgresFixture.CreateContext(cs);
        (await db.Users.CountAsync(u => u.Role == UserRole.Approver, ct)).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task Disable_User_EndsSessionsAtOnceUntilTurnedOnAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var user = api.CreateClient();
        var registered = await JsonAsync(await user.PostAsJsonAsync(Register, new { name = "Nia", email = "nia@acme.test", password = Password }, ct), ct);
        Use(user, registered);
        var url = $"/api/v1/users/{registered.GetProperty("user").GetProperty("id").GetGuid()}";
        using var approver = api.CreateClientAs(UserRole.Approver);
        var self = (await JsonAsync(await approver.GetAsync("/api/v1/auth/me", ct), ct)).GetProperty("id").GetGuid();

        (await approver.PatchAsJsonAsync($"/api/v1/users/{self}", new { disabled = true }, ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var off = await approver.PatchAsJsonAsync(url, new { disabled = true }, ct);
        off.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(off, ct)).GetProperty("disabled").GetBoolean().ShouldBeTrue();

        (await user.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await user.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = "not-the-password" }, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await user.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await approver.PatchAsJsonAsync(url, new { disabled = false }, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await user.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // the old token stays dead
        (await user.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task ResetPassword_TemporaryPassword_OpensOnlyAuthUntilReplaced()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync());
        using var user = api.CreateClient();
        var registered = await JsonAsync(await user.PostAsJsonAsync(Register, new { name = "Nia", email = "nia@acme.test", password = Password }, ct), ct);
        Use(user, registered);
        using var approver = api.CreateClientAs(UserRole.Approver);

        using var reset = await approver.PostAsync($"/api/v1/users/{registered.GetProperty("user").GetProperty("id").GetGuid()}/reset-password", null, ct);
        reset.StatusCode.ShouldBe(HttpStatusCode.OK);
        reset.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var temporary = (await JsonAsync(reset, ct)).GetProperty("temporaryPassword").GetString()!;
        temporary.Length.ShouldBe(16);

        (await user.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await user.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = Password }, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var session = await JsonAsync(await user.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = temporary }, ct), ct);
        session.GetProperty("user").GetProperty("mustChangePassword").GetBoolean().ShouldBeTrue();
        Use(user, session);
        (await user.GetAsync("/api/v1/auth/me", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var blocked = await user.GetAsync("/api/v1/incidents", ct);
        blocked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        blocked.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        using var changed = await user.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = temporary, newPassword = "my-own-password" }, ct);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        Use(user, await JsonAsync(changed, ct));
        (await user.GetAsync("/api/v1/incidents", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task CreateUser_ByApprover_WorksWithSignUpTurnedOff()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new SentinelApiFactory(await postgres.CreateMigratedDatabaseAsync(), new Dictionary<string, string?> { ["Sentinel:Auth:RegistrationEnabled"] = "false" });
        using var approver = api.CreateClientAs(UserRole.Approver);
        using var viewer = api.CreateClientAs(UserRole.Viewer);
        var body = new { name = "Nia", email = "Nia@acme.test", role = "Approver" };

        (await viewer.PostAsJsonAsync("/api/v1/users", body, ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await approver.PostAsJsonAsync("/api/v1/users", new { name = "Nia", email = "nia@acme.test" }, ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var created = await approver.PostAsJsonAsync("/api/v1/users", body, ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await approver.PostAsJsonAsync("/api/v1/users", body, ct)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var json = await JsonAsync(created, ct);
        json.GetProperty("user").GetProperty("role").GetString().ShouldBe("Approver");
        using var login = await approver.PostAsJsonAsync(Login, new { email = "nia@acme.test", password = json.GetProperty("temporaryPassword").GetString() }, ct);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static void Use(HttpClient client, JsonElement session) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());

    private static string[] ErrorFields(JsonElement problem) => problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }
}
