using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using OpenTelemetry.Metrics;
using PaymentsApi.Operations;
using PaymentsApi.Services;
using PaymentsApi.Tests.Infrastructure;

namespace PaymentsApi.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class PaymentsApiTests(PostgresFixture db)
{
    private static readonly object ValidPayment = new { amount = 25.00m, currency = "USD" };

    [Fact]
    [Trait("Id", "UI-T04")]
    [Trait("Category", "Unit")]
    public async Task PostPayments_ValidPayment_Returns201WithAcceptedPayment()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();

        using var response = await client.PostAsJsonAsync("/payments", ValidPayment, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var payment = await response.Content.ReadFromJsonAsync<PaymentResult>(TestContext.Current.CancellationToken);
        payment.ShouldNotBeNull();
        payment.Id.ShouldNotBe(Guid.Empty);
        payment.Status.ShouldBe("Accepted");
    }

    [Theory]
    [Trait("Id", "UI-T05")]
    [Trait("Category", "Unit")]
    [InlineData("0", "EUR", "amount")]
    [InlineData("-5", "EUR", "amount")]
    [InlineData("10", "XYZ", "currency")]
    public async Task PostPayments_InvalidPayment_Returns400WithFieldError(string amount, string currency, string field)
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/payments", new { amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Errors.Keys.ShouldBe([field]);
    }

    [Fact]
    [Trait("Id", "UI-T06")]
    [Trait("Category", "Unit")]
    public async Task PostPayments_BugOff500Payments_NoConnectionsLeftInUse()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString, new Dictionary<string, string?>
        {
            ["PAYMENTS_LEAK_CONNECTIONS"] = "false",
        });
        using var client = app.CreateClient();

        for (var i = 0; i < 500; i++)
        {
            using var response = await client.PostAsJsonAsync("/payments", new { amount = 1m + i, currency = "EUR" }, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        app.Pool.InUse.ShouldBe(0);
    }

    [Fact]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Integration")]
    public async Task Health_DatabaseUp_ReportsHealthy()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var report = await response.Content.ReadFromJsonAsync<HealthReport>(TestContext.Current.CancellationToken);
        report.ShouldBe(new HealthReport("Healthy", "Up", report!.Version));
    }

    [Fact]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Integration")]
    public async Task Health_DatabaseUnreachable_Reports503Unhealthy()
    {
        // Nothing listens on port 1; the start-up schema wait is cut to 0 so the app starts at once.
        await using var app = new PaymentsAppFactory(
            "Host=127.0.0.1;Port=1;Database=payments;Username=none;Password=none;Timeout=1",
            new Dictionary<string, string?> { ["PAYMENTS_STARTUP_DB_WAIT_SECONDS"] = "0" });
        using var client = app.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var report = await response.Content.ReadFromJsonAsync<HealthReport>(TestContext.Current.CancellationToken);
        report!.Status.ShouldBe("Unhealthy");
        report.Database.ShouldBe("Down");
    }

    [Fact]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Integration")]
    public async Task Version_AppVersionSet_ReportsBuildVersion()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString, new Dictionary<string, string?>
        {
            ["APP_VERSION"] = "9.9.9-test",
            ["APP_COMMIT"] = "abc1234",
        });
        using var client = app.CreateClient();

        var info = await client.GetFromJsonAsync<VersionInfo>("/version", TestContext.Current.CancellationToken);

        info.ShouldBe(new VersionInfo("9.9.9-test", "abc1234"));
    }

    [Fact]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Integration")]
    public async Task Version_NoOverride_ReadsVersionFile()
    {
        var expected = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "version.txt"), TestContext.Current.CancellationToken)).Trim();
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();

        var info = await client.GetFromJsonAsync<VersionInfo>("/version", TestContext.Current.CancellationToken);

        info!.Version.ShouldBe(expected);
        info.Version.ShouldNotBe(AppVersion.Unknown);
    }

    [Fact]
    [Trait("Id", "UI-T09")]
    [Trait("Category", "Integration")]
    public async Task Metrics_AfterPayment_ExportsPoolGaugesAndRequestDuration()
    {
        await using var app = new PaymentsAppFactory(db.With("Maximum Pool Size=40"));
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync("/payments", ValidPayment, TestContext.Current.CancellationToken);

        app.Flush();

        var names = app.Metrics.Select(m => m.Name).ToHashSet();
        names.ShouldContain("db.pool.connections_in_use");
        names.ShouldContain("db.pool.connections_max");
        names.ShouldContain("payments.processed");
        names.ShouldContain("http.server.request.duration");
        LastValue(app, "db.pool.connections_max").ShouldBe(40);
        LastValue(app, "db.pool.connections_in_use").ShouldBe(0);

        // Buckets go past Npgsql's 15 s pool timeout, so p95 is not capped at 10 s during the incident.
        var duration = app.Metrics.Last(m => m.Name == "http.server.request.duration");
        var bounds = new List<double>();
        foreach (ref readonly var point in duration.GetMetricPoints())
        {
            foreach (var bucket in point.GetHistogramBuckets())
            {
                bounds.Add(bucket.ExplicitBound);
            }
        }

        bounds.ShouldContain(15);
        bounds.ShouldContain(60);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Traces_Payment_RequestSpanWithDbConnectAndInsertChildren()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync("/payments", ValidPayment, TestContext.Current.CancellationToken);

        app.Flush();

        // The same shape as fixtures/inc-1042/telemetry/spans.json.
        var request = app.Spans.Single(s => s.Kind == ActivityKind.Server && s.DisplayName == "POST /payments");
        var connect = app.Spans.Single(s => s.DisplayName == "db.connect");
        var insert = app.Spans.Single(s => s.DisplayName == "INSERT payments");
        connect.ParentSpanId.ShouldBe(request.SpanId);
        insert.ParentSpanId.ShouldBe(request.SpanId);
        connect.Status.ShouldNotBe(ActivityStatusCode.Error);
        (connect.StartTimeUtc + connect.Duration).ShouldBeLessThanOrEqualTo(insert.StartTimeUtc);
        insert.GetTagItem("db.operation.name").ShouldBe("INSERT");
        app.Spans.ShouldNotContain(s => s.DisplayName.StartsWith("CONNECT", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Logs_Payment_ProcessedLineWithTraceId()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();
        using var response = await client.PostAsJsonAsync("/payments", ValidPayment, TestContext.Current.CancellationToken);

        app.Flush();

        var line = app.Logs.Single(l => l.FormattedMessage?.StartsWith("Payment ", StringComparison.Ordinal) == true);
        line.CategoryName.ShouldBe("PaymentsApi.Services.PaymentProcessor");
        line.FormattedMessage!.ShouldMatch(@"^Payment [0-9a-f-]{36} processed in \d+ ms$");
        line.TraceId.ShouldNotBe(default);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task HealthAndVersion_NotTraced()
    {
        await using var app = new PaymentsAppFactory(db.ConnectionString);
        using var client = app.CreateClient();
        (await client.GetAsync("/health", TestContext.Current.CancellationToken)).Dispose();
        (await client.GetAsync("/version", TestContext.Current.CancellationToken)).Dispose();

        app.Flush();

        app.Spans.ShouldBeEmpty();
    }

    private static long LastValue(PaymentsAppFactory app, string name)
    {
        var metric = app.Metrics.Last(m => m.Name == name);
        long value = 0;
        foreach (ref readonly var point in metric.GetMetricPoints())
        {
            value = point.GetGaugeLastValueLong();
        }

        return value;
    }
}
