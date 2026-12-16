using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Contracts;
using Microsoft.EntityFrameworkCore;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Realtime;
using Sentinel.Infrastructure.Sandbox;
using Sentinel.Infrastructure.Telemetry;

namespace Sentinel.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers every Dev 1 adapter as Fake or Real from Sentinel:Adapters:{Telemetry,Repository,Workspace,Sandbox,
    /// Pipeline,Store,Events} (SRS 13.3). Real implementations are added task by task.
    /// </summary>
    public static IServiceCollection AddSentinelAdapters(this IServiceCollection services, IConfiguration configuration)
    {
        var adapters = configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new SentinelAdapterOptions();
        services.AddOptions<SentinelAdapterOptions>().Bind(configuration.GetSection(SentinelAdapterOptions.SectionName));
        services.AddOptions<FixtureOptions>().Bind(configuration.GetSection(FixtureOptions.SectionName));
        services.AddOptions<ScriptedSandboxOptions>().Bind(configuration.GetSection(ScriptedSandboxOptions.SectionName));
        services.AddOptions<SimulatedPipelineOptions>().Bind(configuration.GetSection(SimulatedPipelineOptions.SectionName));

        services.TryAddSingleton<IClock, SystemClock>();

        if (adapters.Telemetry == AdapterMode.Real)
        {
            services.AddSentinelTelemetryQuery(configuration);
        }
        else
        {
            AddFake<ITelemetryQuery, FixtureTelemetryQuery>(services);
        }

        // GitHub identity first: the git workspace uses its token source (anonymous until the App's credentials are set).
        services.AddSentinelGitHubAccess(configuration);
        if (adapters.Repository == AdapterMode.Real)
        {
            services.AddSentinelRepositoryReader(configuration);
        }
        else
        {
            AddFake<IRepositoryReader, SnapshotRepositoryReader>(services);
            services.TryAddSingleton<IRepositoryAccessCheck, NoRepositoryAccessCheck>();
        }
        if (adapters.Workspace == AdapterMode.Real)
        {
            services.AddSentinelPatchWorkspace(configuration);
        }
        else
        {
            AddFake<IPatchWorkspace, TempDirWorkspace>(services);
        }

        if (adapters.Sandbox == AdapterMode.Real)
        {
            services.AddSentinelSandboxRunner(configuration);
        }
        else
        {
            AddFake<ISandboxRunner, ScriptedSandboxRunner>(services);
        }

        if (adapters.Pipeline == AdapterMode.Real)
        {
            services.AddSentinelPipelineGateway(configuration);
        }
        else
        {
            AddFake<IPipelineGateway, SimulatedPipelineGateway>(services);
        }

        if (adapters.Store == AdapterMode.Real)
        {
            services.EnsurePersistence(configuration);
            services.TryAddSingleton<IIncidentStore, EfIncidentStore>();
        }
        else
        {
            AddFake<IIncidentStore, InMemoryIncidentStore>(services);
        }

        // The real verifier comes with AddSentinelOrchestration; Fake is the database-backed simulation (PL-16).
        if (adapters.Verifier == AdapterMode.Fake)
        {
            services.EnsurePersistence(configuration);
            services.AddOptions<FakeVerifierOptions>().Bind(configuration.GetSection(FakeVerifierOptions.SectionName))
                .Validate(o => o.Result != Domain.VerificationResultKind.Pending, "Sentinel:FakeVerifier:Result must be Passed, Failed or Inconclusive.")
                .Validate(o => o.PendingSeconds is >= 0 and <= 3600, "Sentinel:FakeVerifier:PendingSeconds must be 0..3600.")
                .ValidateOnStart();
            services.TryAddSingleton<IDeploymentVerifier, SimulatedDeploymentVerifier>();
        }

        services.AddOptions<EventOptions>().Bind(configuration.GetSection(EventOptions.SectionName));
        if (adapters.Events == AdapterMode.Real)
        {
            services.EnsurePersistence(configuration);
            services.TryAddSingleton<PersistingEventPublisher>();
            services.TryAddSingleton<IEventPublisher>(sp => sp.GetRequiredService<PersistingEventPublisher>());
        }
        else
        {
            AddFake<IEventPublisher, RecordingEventPublisher>(services);
        }

        return services;
    }

    /// <summary>Adds the DbContext factory once, whichever Real adapter needs it first.</summary>
    internal static void EnsurePersistence(this IServiceCollection services, IConfiguration configuration)
    {
        if (!services.Any(d => d.ServiceType == typeof(IDbContextFactory<SentinelDbContext>)))
        {
            services.AddSentinelPersistence(configuration);
        }
    }

    /// <summary>The fake under its own type too, so tests can script it.</summary>
    private static void AddFake<TContract, TFake>(IServiceCollection services)
        where TContract : class
        where TFake : class, TContract
    {
        services.TryAddSingleton<TFake>();
        services.TryAddSingleton<TContract>(sp => sp.GetRequiredService<TFake>());
    }
}
