using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Contracts;
using Sentinel.Infrastructure;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.IntegrationTests.Persistence;

public sealed class AdapterRegistrationTests
{
    [Theory]
    [InlineData("Real", typeof(EfIncidentStore))]
    [InlineData("Fake", typeof(InMemoryIncidentStore))]
    [Trait("Category", "Integration")]
    public void AddSentinelAdapters_StoreSwitch_ResolvesMatchingImplementation(string mode, Type expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Store"] = mode,
            ["ConnectionStrings:Sentinel"] = "Host=localhost;Database=unused",
        }).Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddLogging();
        services.AddSentinelPersistence(configuration);
        services.AddSentinelAdapters(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IIncidentStore>().ShouldBeOfType(expected);
    }
}
