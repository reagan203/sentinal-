using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using PaymentsApi.Operations;
using PaymentsApi.Tests.Infrastructure;

namespace PaymentsApi.Tests;

/// <summary>
/// The planted bug (UI-T07). These tests prove v1.4.2 really leaks, so they can only pass while the bug is in
/// the code: once Sentinel's fix (fixtures/inc-1042/repo/expected-fix.diff) lands, the flag no longer leaks and
/// they fail by design. They are explicit, so CI and the sandbox never run them; run them with
/// dotnet test --solution PaymentsApi.sln --explicit only
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ConnectionLeakTests(PostgresFixture db)
{
    [Fact(Explicit = true)]
    [Trait("Id", "UI-T07")]
    [Trait("Category", "Integration")]
    public async Task PostPayments_BugOn120Payments_PoolExhaustedAndLaterRequestsFailWithTimeoutLog()
    {
        // Npgsql's default pool is 100; stay under the server's own limit when it is lower.
        var poolSize = Math.Min(100, db.MaxServerConnections - 20);
        var payments = poolSize + 20;
        await using var app = new PaymentsAppFactory(
            db.With($"Maximum Pool Size={poolSize};Timeout=2"),
            new Dictionary<string, string?> { ["PAYMENTS_LEAK_CONNECTIONS"] = "true", ["PAYMENTS_LEAK_RATE"] = "1" });
        using var client = app.CreateClient();

        for (var i = 0; i < poolSize; i++)
        {
            using var accepted = await client.PostAsJsonAsync("/payments", new { amount = 10m, currency = "EUR" }, TestContext.Current.CancellationToken);
            accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        app.Pool.InUse.ShouldBe(poolSize);

        // Every later request waits out the pool timeout, then fails.
        var later = await Task.WhenAll(Enumerable.Range(0, payments - poolSize).Select(async _ =>
        {
            using var response = await client.PostAsJsonAsync("/payments", new { amount = 10m, currency = "EUR" }, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }));
        later.ShouldAllBe(status => status == HttpStatusCode.InternalServerError);

        app.Flush();
        var failures = app.Logs.Where(l => l.FormattedMessage?.StartsWith("Payment failed: ", StringComparison.Ordinal) == true).ToList();
        failures.Count.ShouldBe(payments - poolSize);
        failures.ShouldAllBe(l => l.FormattedMessage!.Contains("Npgsql.NpgsqlException (0x80004005): The connection pool has been exhausted"));
        failures.ShouldAllBe(l => l.CategoryName == "PaymentsApi.Services.PaymentProcessor" && l.TraceId != default);

        var waits = app.Spans.Where(s => s.DisplayName == "db.connect" && s.Status == ActivityStatusCode.Error).ToList();
        waits.Count.ShouldBe(payments - poolSize);
        waits.ShouldAllBe(s => s.Duration >= TimeSpan.FromSeconds(1.9));

        // /health uses its own pool, so it still answers while the payments pool is exhausted.
        (await client.GetAsync("/health", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public async Task AdminLeak_TokenRequired_TogglesTheBugLive()
    {
        await using var app = new PaymentsAppFactory(
            db.With("Maximum Pool Size=20;Timeout=2"),
            new Dictionary<string, string?> { [OperationsEndpoints.AdminTokenKey] = "test-admin-token" });
        using var client = app.CreateClient();

        using var unauthorised = await client.PutAsJsonAsync("/admin/leak", new LeakSettings(true, 1), TestContext.Current.CancellationToken);
        unauthorised.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        client.DefaultRequestHeaders.Add(OperationsEndpoints.AdminTokenHeader, "test-admin-token");
        using var turnedOn = await client.PutAsJsonAsync("/admin/leak", new LeakSettings(true, 1), TestContext.Current.CancellationToken);
        turnedOn.StatusCode.ShouldBe(HttpStatusCode.OK);

        for (var i = 0; i < 5; i++)
        {
            (await client.PostAsJsonAsync("/payments", new { amount = 10m, currency = "EUR" }, TestContext.Current.CancellationToken)).Dispose();
        }

        app.Pool.InUse.ShouldBe(5);
    }
}

[Collection(DatabaseCollection.Name)]
public sealed class AdminEndpointTests(PostgresFixture db)
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminLeak_NoTokenConfigured_NotFound()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();

        using var response = await client.GetAsync("/admin/leak", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AdminLeak_ValidToken_ReadsAndRejectsBadRate()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString, new Dictionary<string, string?>
        {
            [OperationsEndpoints.AdminTokenKey] = "test-admin-token",
        });
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(OperationsEndpoints.AdminTokenHeader, "test-admin-token");

        var current = await client.GetFromJsonAsync<LeakSettings>("/admin/leak", TestContext.Current.CancellationToken);
        using var bad = await client.PutAsJsonAsync("/admin/leak", new LeakSettings(true, 2), TestContext.Current.CancellationToken);

        current.ShouldBe(new LeakSettings(false, 0.05));
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
