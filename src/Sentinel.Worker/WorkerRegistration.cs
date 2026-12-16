using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Agents;
using Sentinel.Application.Orchestration;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Infrastructure.Remediations;
using Sentinel.Infrastructure.Telemetry.Redaction;
using Sentinel.Worker.Jobs;
using Sentinel.Worker.Orchestration;

namespace Sentinel.Worker;

public static class WorkerRegistration
{
    /// <summary>
    /// Job runner, built-in handlers and the startup gate (PL-10). Register Dev 2's IOrchestrator and extra
    /// IJobHandlers before or after this call; the placeholder orchestrator is only used when none is registered.
    /// </summary>
    public static IServiceCollection AddSentinelWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSentinelJobQueue(configuration);
        services.AddOptions<PruneOptions>().Bind(configuration.GetSection(PruneOptions.SectionName));
        // PL-19 (NFR-S3, deep-end A4): the same redactor as ingest and the sandbox, for prompt inputs built in this host.
        services.TryAddSingleton<ISecretRedactor, SecretRedactor>();

        services.TryAddSingleton<IStartupGate, MigratedDatabaseGate>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkerStartupTask, SchedulePruneOnStart>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, DetectionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, DeploymentGuardHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkerStartupTask, ScheduleDetectionOnStart>());
        var adapters = configuration.GetSection(SentinelAdapterOptions.SectionName).Get<SentinelAdapterOptions>() ?? new SentinelAdapterOptions();
        if (adapters.Sandbox == AdapterMode.Real)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkerStartupTask, SandboxJanitorOnStart>());
        }

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, IncidentRunHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, TelemetryPruneHandler>());
        services.AddSentinelPipelineProcessing(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, WebhookProcessHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, PipelinePollHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, DeploymentRecordedHandler>());
        services.AddSentinelWriteSide(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, ApprovalRecordedHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkerStartupTask, SchedulePipelinePollOnStart>());
        if (adapters.Pipeline == AdapterMode.Fake)
        {
            // PL-14 fake: the simulated GitHub also runs CI, merges, and reports the deployments cd.yml would.
            services.AddOptions<SimulatedPipelineOptions>().Bind(configuration.GetSection(SimulatedPipelineOptions.SectionName));
            services.AddSentinelDeployments(configuration);
            services.TryAddSingleton<IPipelineSimulation, JobPipelineSimulation>();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobHandler, SimulatedDeliveryHandler>());
        }

        services.TryAddSingleton<IIncidentLocator, EfIncidentLocator>();
        services.TryAddSingleton<IServiceDirectory, EfServiceDirectory>();
        services.TryAddSingleton<IDeploymentCatalog, EfDeploymentCatalog>();
        services.TryAddSingleton<IRollbackProposer, EfRollbackProposer>();
        services.AddSentinelOrchestration(configuration);
        services.TryAddSingleton<IOrchestrator, PlaceholderOrchestrator>();
        RecordingDeploymentVerifier.Wrap(services);

        services.AddSingleton<JobRunner>();
        services.AddHostedService(sp => sp.GetRequiredService<JobRunner>());

        // The host must wait longer than the job grace period, or running jobs are cut off before release.
        services.Configure<HostOptions>(o =>
        {
            var grace = configuration.GetValue<TimeSpan?>($"{JobOptions.SectionName}:{nameof(JobOptions.ShutdownGrace)}") ?? new JobOptions().ShutdownGrace;
            o.ShutdownTimeout = grace + TimeSpan.FromSeconds(10);
        });
        return services;
    }
}
