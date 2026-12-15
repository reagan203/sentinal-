using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Infrastructure;
using Sentinel.Worker;

namespace Sentinel.UnitTests.Worker;

/// <summary>The worker hosts the orchestrator, so it must write to the same store and event stream as the API.</summary>
[Trait("Category", "Unit")]
public sealed class OrchestratorWiringTests
{
    [Theory]
    [InlineData("Demo")]
    [InlineData("Fixture")]
    public void WorkerSettings_StoreAndEvents_MatchTheApi(string environment)
    {
        var api = Adapters(Path.Combine("src", "Sentinel.Api", $"appsettings.{environment}.json"));
        var worker = Adapters(Path.Combine("src", "Sentinel.Worker", $"appsettings.{environment}.json"));

        foreach (var adapter in new[] { "Store", "Events" })
        {
            worker[adapter].ShouldBe(api[adapter], $"{adapter} differs between the API and the worker in appsettings.{environment}.json");
        }
    }

    [Fact]
    public void AddSentinelWorker_RealOrchestratorWithReplayLlm_ResolvesWithoutAnApiKey()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sentinel"] = "Host=localhost;Database=unused;Username=unused;Password=unused",
            ["Sentinel:Adapters:Store"] = "Real",
            ["Sentinel:Adapters:Events"] = "Real",
            ["Sentinel:Adapters:Orchestrator"] = "Real",
            ["Sentinel:Adapters:Llm"] = "Fake",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);

        // Same order as Sentinel.Worker/Program.cs.
        services.AddSentinelAdapters(configuration);
        services.AddSentinelWorker(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IOrchestrator>().ShouldBeOfType<IncidentOrchestrator>();
    }

    private static Dictionary<string, string> Adapters(string relativePath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), relativePath)));
        return doc.RootElement.GetProperty("Sentinel").GetProperty("Adapters").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".env.example")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (.env.example) not found.");
    }
}
