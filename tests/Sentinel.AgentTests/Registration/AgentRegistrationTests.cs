using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Sentinel.AgentTests.Fakes;
using Sentinel.Agents;
using Sentinel.Agents.Llm;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Domain;

namespace Sentinel.AgentTests.Registration;

[Trait("Category", "Agent")]
public sealed class AgentRegistrationTests
{
    private static ServiceProvider Build(Dictionary<string, string?> settings, bool withPlatform = true)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Orchestrator"] = "Real",
            ["Sentinel:Adapters:Verifier"] = "Real",
        }.Concat(settings).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value)).Build();

        var svc = new ServiceCollection();
        svc.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        svc.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        svc.AddSingleton<IClock>(new ManualClock());
        svc.AddSingleton(Substitute.For<IIncidentStore>());
        svc.AddSingleton(Substitute.For<IEventPublisher>());
        svc.AddSingleton(Substitute.For<IJobScheduler>());
        svc.AddSingleton(Substitute.For<ISandboxRunner>());
        svc.AddSingleton(Substitute.For<IPipelineGateway>());
        svc.AddSingleton(Substitute.For<ITelemetryQuery>());
        svc.AddSingleton(Substitute.For<IRepositoryReader>());
        if (withPlatform)
        {
            svc.AddSingleton(Substitute.For<IIncidentLocator>());
            svc.AddSingleton(Substitute.For<IDeploymentCatalog>());
        }

        svc.AddSentinelOrchestration(cfg);
        return svc.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [Fact]
    [Trait("Id", "AI-R01")]
    public void ReplayMode_ResolvesOrchestrator_AllFiveAgents_AndVerifier()
    {
        using var sp = Build([]);
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<IOrchestrator>().ShouldBeOfType<IncidentOrchestrator>();
        scope.ServiceProvider.GetServices<IIncidentAgent>().Select(a => a.Name).ShouldBe(
            [AgentNames.Investigation, AgentNames.Diagnosis, AgentNames.CodeAnalysis, AgentNames.Remediation, AgentNames.Verification], ignoreOrder: true);
        sp.GetRequiredService<IDeploymentVerifier>().ShouldBeOfType<DeploymentVerifier>();
        scope.ServiceProvider.GetRequiredService<ILlmProvider>().ShouldBeOfType<MeteredLlmProvider>();
        sp.GetRequiredService<ReplayLlmProvider>().ShouldNotBeNull();
    }

    [Fact]
    [Trait("Id", "AI-R02")]
    public void RealLlm_WithKey_ResolvesGemini()
    {
        using var sp = Build(new() { ["Sentinel:Adapters:Llm"] = "Real", ["Sentinel:Gemini:cfgApiKey"] = "k" });
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<ILlmProvider>().ShouldBeOfType<MeteredLlmProvider>();
        scope.ServiceProvider.GetRequiredService<GeminiLlmProvider>().ShouldNotBeNull();
    }

    [Fact]
    [Trait("Id", "AI-R03")]
    public void RealLlm_WithoutKey_FailsValidation()
    {
        using var sp = Build(new() { ["Sentinel:Adapters:Llm"] = "Real" });
        Should.Throw<OptionsValidationException>(() => sp.GetRequiredService<IOptions<GeminiOptions>>().Value);
    }

    [Fact]
    [Trait("Id", "AI-R04")]
    public void InvalidOrchestrationLimits_FailValidation()
    {
        using var sp = Build(new() { ["Sentinel:Orchestration:cfgMaxAttempts"] = "0" });
        Should.Throw<OptionsValidationException>(() => sp.GetRequiredService<IOptions<OrchestrationOptions>>().Value);
    }

    [Fact]
    [Trait("Id", "AI-R05")]
    public async Task WithoutPlatformPorts_UnwiredDefaultsFailClearly()
    {
        using var sp = Build([], withPlatform: false);
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => sp.GetRequiredService<IIncidentLocator>().FindIncidentIdByRemediationAsync(Guid.NewGuid(), CancellationToken.None));
        ex.Message.ShouldContain("register");
    }

    [Fact]
    [Trait("Id", "AI-R06")]
    public void PlatformRegistrations_AreNotOverridden()
    {
        var mine = Substitute.For<ILlmProvider>();
        var cfg = new ConfigurationBuilder().Build();
        var svc = new ServiceCollection();
        svc.AddSingleton(mine);
        svc.AddSentinelOrchestration(cfg);
        using var sp = svc.BuildServiceProvider();
        sp.GetRequiredService<ILlmProvider>().ShouldBeSameAs(mine);
    }
}
