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

        svcColl.AddOptions<OrchestrationOptions>()
            .Bind(cfg.GetSection(OrchestrationOptions.SectionName))
            .Validate(o => o.cfgMaxAttempts >= 1 && o.cfgMaxAgentRuns >= 1 && o.cfgVerifyPollSecs >= 1
                           && o.cfgVerifyDeadlineSecs >= o.cfgVerifyPollSecs && o.cfgSandboxTimeoutSecs >= 1
                           && o.cfgTokenBudget >= 1 && o.cfgLlmTimeoutSecs >= 1 && o.cfgHealthyMinutes >= 1 && o.cfgGuardWindowSecs >= 1,
                $"{OrchestrationOptions.SectionName} limits must be positive and the verify deadline must not be shorter than the poll interval")
            .ValidateOnStart();

        if (cfgAdapters.Llm == AdapterMode.Real)
        {
            switch (cfg.GetValue(LlmHttpOptions.VendorKey, LlmVendor.Gemini))
            {
                case LlmVendor.Anthropic:
                    AddVendor<AnthropicLlmProvider, AnthropicOptions>(svcColl, cfg, AnthropicOptions.SectionName);
                    break;
                case LlmVendor.OpenAI:
                    AddVendor<OpenAiLlmProvider, OpenAiOptions>(svcColl, cfg, OpenAiOptions.SectionName);
                    break;
                default:
                    AddVendor<GeminiLlmProvider, GeminiOptions>(svcColl, cfg, GeminiOptions.SectionName);
                    break;
            }
        }
        else
        {
            svcColl.TryAddSingleton(_ => new ReplayLlmProvider());
            svcColl.TryAddScoped<ILlmProvider>(sp => Metered<ReplayLlmProvider>(sp));
        }

        svcColl.TryAddScoped<LlmUsageMeter>();

        svcColl.TryAddSingleton<IServiceDirectory, ConfiguredServiceDirectory>();
        svcColl.TryAddSingleton<IIncidentLocator, UnwiredIncidentLocator>();
        svcColl.TryAddSingleton<IDeploymentCatalog, UnwiredDeploymentCatalog>();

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

    private static void AddVendor<TProvider, TOpts>(IServiceCollection svcColl, IConfiguration cfg, string cfgSection)
        where TProvider : class, ILlmProvider
        where TOpts : LlmHttpOptions
    {
        svcColl.AddOptions<TOpts>()
            .Bind(cfg.GetSection(cfgSection))
            .Validate(o => !o.Validate().Any(), $"{cfgSection} is invalid")
            .ValidateOnStart();
        svcColl.AddHttpClient<TProvider>();
        svcColl.TryAddScoped<ILlmProvider>(sp => Metered<TProvider>(sp));
    }

    private static MeteredLlmProvider Metered<TProvider>(IServiceProvider sp) where TProvider : ILlmProvider =>
        new(sp.GetRequiredService<TProvider>(), sp.GetRequiredService<LlmUsageMeter>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OrchestrationOptions>>());
}
