using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Remediations;
using Sentinel.IntegrationTests.Infrastructure;
using Sentinel.IntegrationTests.Persistence;
using Sentinel.Worker.Jobs;

namespace Sentinel.IntegrationTests.Detection;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class DetectionHandlerTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Id", "AI-T22")]
    public async Task ErrorRateBreach_OpensOneIncident_DedupesWhileOpenAndFor15MinAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededWithoutIncidentsAsync(ct);
        await using var api = new SentinelApiFactory(cs);
        var tsClock = new ManualClock(DateTimeOffset.UtcNow);
        var detSut = Handler(api, tsClock, new() { [MetricNames.ErrorRate] = 0.47, [MetricNames.RequestCount] = 500 });

        (await detSut.EvaluateAllAsync(ct)).ShouldBe(1);
        (await detSut.EvaluateAllAsync(ct)).ShouldBe(0);

        await using (var db = PostgresFixture.CreateContext(cs))
        {
            var incOpened = await db.Incidents.SingleAsync(ct);
            incOpened.Fingerprint.ShouldBe("payments-api:detect:ErrorRate");
            incOpened.Title.ShouldContain("error rate");
            (await db.Jobs.CountAsync(j => j.Kind == JobKinds.IncidentRun && j.IncidentId == incOpened.Id, ct)).ShouldBe(1);
            await db.Incidents.ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IncidentState.Resolved), ct);
        }

        (await detSut.EvaluateAllAsync(ct)).ShouldBe(0);
        tsClock.Advance(TimeSpan.FromMinutes(16));
        (await detSut.EvaluateAllAsync(ct)).ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task SeveralRulesBreached_OneFault_OneIncidentWithTheOthersAsEvidence()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededWithoutIncidentsAsync(ct);
        await using var api = new SentinelApiFactory(cs);
        var tsClock = new ManualClock(DateTimeOffset.UtcNow);
        var metrics = new Dictionary<string, double> { [MetricNames.PoolUsagePct] = 98, [MetricNames.P95LatencyMs] = 4100 };
        var detSut = Handler(api, tsClock, metrics);

        (await detSut.EvaluateAllAsync(ct)).ShouldBe(1); // latency and pool together
        metrics[MetricNames.ErrorRate] = 0.47;            // errors follow while Sentinel is already on it
        metrics[MetricNames.RequestCount] = 500;
        tsClock.Advance(TimeSpan.FromMinutes(20));
        (await detSut.EvaluateAllAsync(ct)).ShouldBe(0);
        (await detSut.EvaluateAllAsync(ct)).ShouldBe(0);

        await using var db = PostgresFixture.CreateContext(cs);
        var incident = await db.Incidents.SingleAsync(ct);
        incident.Fingerprint.ShouldBe("payments-api:detect:LatencyP95");
        (await db.Evidence.Where(e => e.IncidentId == incident.Id).Select(e => e.ToolCallId).ToListAsync(ct))
            .ShouldBe(["payments-api:detect:PoolUsage", "payments-api:detect:ErrorRate"], ignoreOrder: true);

        // Once a human has the incident, a new kind of breach is news and opens its own.
        await db.Incidents.ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IncidentState.Escalated), ct);
        (await detSut.EvaluateAllAsync(ct)).ShouldBe(1);
        (await db.Incidents.CountAsync(ct)).ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "PL-24")]
    public async Task EvaluateAll_SeveralRulesOfOneService_ReadsEachSeriesOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var cs = await SeededWithoutIncidentsAsync(ct);
        await using var api = new SentinelApiFactory(cs);
        var read = new System.Collections.Concurrent.ConcurrentBag<string>();

        await Handler(api, new ManualClock(DateTimeOffset.UtcNow), new() { [MetricNames.RequestCount] = 500 }, read).EvaluateAllAsync(ct);

        read.ShouldContain($"payments-api/{MetricNames.RequestCount}"); // every rule needs it to know there was traffic
        read.GroupBy(series => series).ShouldAllBe(series => series.Count() == 1);
    }

    private async Task<string> SeededWithoutIncidentsAsync(CancellationToken ct)
    {
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(cs);
        await DemoSeeder.SeedAsync(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SENTINEL_SEED_PASSWORD"] = SentinelApiFactory.SeedPassword }).Build(), new ManualClock(), NullLogger.Instance, ct);
        await db.Incidents.ExecuteDeleteAsync(ct);
        return cs;
    }

    private static DetectionHandler Handler(SentinelApiFactory api, IClock clock, Dictionary<string, double> metrics,
        System.Collections.Concurrent.ConcurrentBag<string>? read = null)
    {
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                read?.Add($"{c[0]}/{c[1]}");
                var tsTo = (DateTimeOffset)c[3];
                var metValue = metrics.GetValueOrDefault((string)c[1]);
                return Task.FromResult<IReadOnlyList<MetricPoint>>([
                    new MetricPoint(tsTo.AddSeconds(-90), metValue, new Dictionary<string, string>()),
                    new MetricPoint(tsTo.AddSeconds(-30), metValue, new Dictionary<string, string>()),
                ]);
            });
        return new DetectionHandler(api.Services.GetRequiredService<IDbContextFactory<SentinelDbContext>>(), telemetry,
            api.Services.GetRequiredService<IncidentCommands>(), new EfIncidentStore(api.Services.GetRequiredService<IDbContextFactory<SentinelDbContext>>()),
            api.Services.GetRequiredService<IEventPublisher>(), clock, NullLogger<DetectionHandler>.Instance);
    }
}
