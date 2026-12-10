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

public static class AgentRegistration
{
    public static IServiceCollection AddSentinelOrchestration(
        this IServiceCollection svcColl,
        IConfiguration cfg)
    {
        var cfgAdapters = cfg.GetSection(SentinelAdapterOptions.SectionName)
            .Get<SentinelAdapterOptions>() ?? new SentinelAdapterOptions();

        if (cfgAdapters.Llm == AdapterMode.Real)
        {
            svcColl.AddOptions<GeminiOptions>()
                .Bind(cfg.GetSection(GeminiOptions.SectionName))
                .ValidateOnStart();
            svcColl.AddHttpClient<GeminiLlmProvider>();
            svcColl.TryAddSingleton<ILlmProvider, GeminiLlmProvider>();
        }
        else
        {
            svcColl.TryAddSingleton<ILlmProvider, ReplayLlmProvider>();
        }

        if (cfgAdapters.Orchestrator == AdapterMode.Real)
            svcColl.TryAddScoped<IOrchestrator, IncidentOrchestrator>();

        if (cfgAdapters.Verifier == AdapterMode.Real)
            svcColl.TryAddSingleton<IDeploymentVerifier, DeploymentVerifier>();

        svcColl.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, InvestigationAgent>());
        svcColl.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, DiagnosisAgent>());
        svcColl.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, CodeAnalysisAgent>());
        svcColl.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, RemediationAgent>());
        svcColl.TryAddEnumerable(ServiceDescriptor.Scoped<IIncidentAgent, VerificationAgent>());

        return svcColl;
    }
}
