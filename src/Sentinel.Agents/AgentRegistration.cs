using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Agents.CodeAnalysis;
using Sentinel.Agents.Diagnosis;
using Sentinel.Agents.Investigation;
using Sentinel.Agents.Llm;
using Sentinel.Agents.Remediation;
using Sentinel.Agents.Verification;
using Sentinel.Application.Deployments;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;

namespace Sentinel.Agents;

/// <summary>
/// Registers the AI layer: LLM provider, orchestrator, all agents, and the deployment verifier.
/// Call this from the worker's Program.cs before or after AddSentinelWorker.
/// </summary>
public static class AgentRegistration
{
    public static IServiceCollection AddSentinelOrchestration(
        this IServiceCollection services,
        IConfiguration config)
    {
        var adapters = config.GetSection(SentinelAdapterOptions.SectionName)
            .Get<SentinelAdapterOptions>() ?? new SentinelAdapterOptions();

        // LLM provider
        if (adapters.Llm == AdapterMode.Real)
        {
            services.AddOptions<GeminiOptions>()
                .Bind(config.GetSection(GeminiOptions.SectionName))
                .ValidateOnStart();
            services.AddHttpClient<GeminiLlmProvider>();
            services.TryAddSingleton<ILlmProvider, GeminiLlmProvider>();
        }
        else
        {
            services.TryAddSingleton<ILlmProvider, ReplayLlmProvider>();
        }

        // Orchestrator
        if (adapters.Orchestrator == AdapterMode.Real)
        {
            services.TryAddScoped<IOrchestrator, IncidentOrchestrator>();
        }

        // Deployment verifier
        if (adapters.Verifier == AdapterMode.Real)
        {
            services.TryAddSingleton<IDeploymentVerifier, DeploymentVerifier>();
        }

        // Agents — always registered (used by Real orchestrator)
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, InvestigationAgent>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, DiagnosisAgent>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, CodeAnalysisAgent>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, RemediationAgent>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, VerificationAgent>());

        return services;
    }
}
