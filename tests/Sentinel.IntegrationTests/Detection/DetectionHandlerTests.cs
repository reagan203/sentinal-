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
        var cs = await postgres.CreateMigratedDatabaseAsync();
        await using (var db = PostgresFixture.CreateContext(cs))
        {
            await DemoSeeder.SeedAsync(db, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SENTINEL_SEED_PASSWORD"] = SentinelApiFactory.SeedPassword }).Build(), new ManualClock(), NullLogger.Instance, ct);
            await db.Incidents.ExecuteDeleteAsync(ct);
        }

        await using var api = new SentinelApiFactory(cs);
        var tsClock = new ManualClock(DateTimeOffset.UtcNow);
        var telemetry = Substitute.For<ITelemetryQuery>();
        telemetry.GetMetricSeriesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                var tsTo = (DateTimeOffset)c[3];
                double metValue = (string)c[1] switch
                {
                    MetricNames.ErrorRate => 0.47,
                    MetricNames.RequestCount => 500,
                    _ => 0,
                };
                return Task.FromResult<IReadOnlyList<MetricPoint>>([
                    new MetricPoint(tsTo.AddSeconds(-90), metValue, new Dictionary<string, string>()),
                    new MetricPoint(tsTo.AddSeconds(-30), metValue, new Dictionary<string, string>()),
                ]);
            });
        var contexts = api.Services.GetRequiredService<IDbContextFactory<SentinelDbContext>>();
        var detSut = new DetectionHandler(contexts, telemetry, api.Services.GetRequiredService<IncidentCommands>(), tsClock, NullLogger<DetectionHandler>.Instance);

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
}
