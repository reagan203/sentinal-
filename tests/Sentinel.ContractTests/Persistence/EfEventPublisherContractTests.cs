using Microsoft.Extensions.Options;
using Sentinel.ContractTests.Contracts;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Realtime;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Persistence;

/// <summary>CT-10 against PersistingEventPublisher on a real Postgres (PL-09).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class EfEventPublisherContractTests(PostgresFixture postgres) : EventPublisherContract
{
    private string? _connectionString;

    protected override async Task<IEventPublisher> CreateSutAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        return new PersistingEventPublisher(PostgresFixture.CreateFactory(_connectionString), Options.Create(new EventOptions()), new SystemClock());
    }

    protected override async Task<Guid> CreateIncidentAsync()
    {
        await using var db = PostgresFixture.CreateContext(_connectionString!);
        var now = new DateTimeOffset(2026, 11, 28, 14, 31, 5, TimeSpan.Zero);
        var project = new Project { Id = Guid.NewGuid(), Name = "Demo", CreatedAt = now };
        var service = new Service { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "payments-api", Language = "csharp", CreatedAt = now };
        project.Services.Add(service);
        var incident = new Incident
        {
            Id = Guid.NewGuid(), Key = "INC-" + Random.Shared.Next(10_000, 99_999), ServiceId = service.Id, Title = "t",
            Severity = Severity.High, Fingerprint = "f", StartedAt = now,
        };
        db.Projects.Add(project);
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }
}
