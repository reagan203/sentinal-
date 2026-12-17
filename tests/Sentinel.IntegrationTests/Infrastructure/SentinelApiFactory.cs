using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Api.Auth;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.IntegrationTests.Infrastructure;

/// <summary>The real API host on a test database. UseSetting values reach builder.Configuration before services are built.</summary>
public sealed class SentinelApiFactory(string connectionString, IReadOnlyDictionary<string, string?>? settings = null, string environment = "Testing")
    : WebApplicationFactory<Sentinel.Api.Controllers.IngestController>
{
    public const string CollectorToken = "test-collector-token-0123456789";
    public const string PipelineToken = "test-pipeline-token-0123456789";
    public const string JwtKey = "test-only-jwt-signing-key-0123456789abcdef";
    public const string SeedPassword = "Test!Seed-Password1";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:Sentinel", connectionString);
        builder.UseSetting("Sentinel:Ingest:CollectorToken", CollectorToken);
        builder.UseSetting("SENTINEL_JWT_KEY", JwtKey);
        builder.UseSetting("SENTINEL_PIPELINE_TOKEN", PipelineToken);
        builder.UseSetting("SENTINEL_SEED_PASSWORD", SeedPassword);
        builder.UseSetting("Sentinel:Settings:LoadTimeout", "00:00:00"); // one attempt: some tests have no database
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }
    }

    public HttpClient CreateCollectorClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", CollectorToken);
        return client;
    }

    /// <summary>A client with a JWT for a synthetic user of the given role (no database row needed).</summary>
    public HttpClient CreateClientAs(UserRole role)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TokenFor(role));
        return client;
    }

    public string TokenFor(UserRole role)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id, Name = $"Test {role}", Email = $"{role.ToString().ToLowerInvariant()}-{id:N}@test.local", Role = role, CreatedAt = DateTimeOffset.UtcNow,
        };
        using (var db = Services.GetRequiredService<IDbContextFactory<SentinelDbContext>>().CreateDbContext())
        {
            db.Users.Add(user);
            db.SaveChanges();
        }

        return Services.GetRequiredService<JwtTokenIssuer>().Issue(user).Token;
    }
}
