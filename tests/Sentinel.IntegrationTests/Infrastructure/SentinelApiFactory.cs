using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Sentinel.IntegrationTests.Infrastructure;

/// <summary>The real API host on a test database. UseSetting values reach builder.Configuration before services are built.</summary>
public sealed class SentinelApiFactory(string connectionString, IReadOnlyDictionary<string, string?>? settings = null, string environment = "Testing") : WebApplicationFactory<Sentinel.Api.Controllers.IngestController>
{
    public const string CollectorToken = "test-collector-token-0123456789";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:Sentinel", connectionString);
        builder.UseSetting("Sentinel:Ingest:CollectorToken", CollectorToken);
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
}
