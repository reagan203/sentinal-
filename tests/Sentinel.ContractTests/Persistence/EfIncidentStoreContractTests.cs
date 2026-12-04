using Sentinel.ContractTests.Contracts;
using Sentinel.Contracts;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.IntegrationTests.Persistence;

namespace Sentinel.ContractTests.Persistence;

/// <summary>CT-08 and CT-09 against EfIncidentStore on a real Postgres (PL-04). Each test gets a fresh migrated database.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class EfIncidentStoreContractTests(PostgresFixture postgres) : IncidentStoreContract
{
    private string? _connectionString;

    protected override async Task<IIncidentStore> CreateSutAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        return new EfIncidentStore(PostgresFixture.CreateFactory(_connectionString));
    }

    protected override async Task<Guid> CreateServiceAsync()
    {
        await using var db = PostgresFixture.CreateContext(_connectionString!);
        var project = new Project { Id = Guid.NewGuid(), Name = "Demo", CreatedAt = T0 };
        var service = new Service { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "payments-api", Language = "csharp", CreatedAt = T0 };
        project.Services.Add(service);
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return service.Id;
    }
}
