using System.Text.Json;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Jobs;
using Sentinel.Infrastructure.Pipeline;

namespace Sentinel.Worker.Jobs;

/// <summary>"webhook.process" (PL-15): applies one stored GitHub delivery. Enqueued by the API in the same transaction as the delivery.</summary>
public sealed class WebhookProcessHandler(PipelineEventProcessor processor) : IJobHandler
{
    public string Kind => PipelineJobKinds.WebhookProcess;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        var deliveryId = context.Payload is { } p && p.TryGetProperty("deliveryId", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;
        if (string.IsNullOrEmpty(deliveryId))
        {
            throw new InvalidOperationException("webhook.process job without a deliveryId.");
        }

        await processor.ProcessDeliveryAsync(deliveryId, ct);
    }
}

/// <summary>
/// "pipeline.poll" (PL-15, deep-end O7): the safety net when webhooks do not arrive. Refreshes runs that are not
/// completed and schedules itself again after Sentinel:Pipeline:PollInterval while any remain. Active only with
/// Sentinel:Pipeline:PollingEnabled = true and Sentinel:Adapters:Pipeline = Real.
/// </summary>
public sealed class PipelinePollHandler(
    PipelineEventProcessor processor,
    IPipelineGateway gateway,
    Microsoft.Extensions.Options.IOptions<PipelineOptions> options) : IJobHandler
{
    public string Kind => PipelineJobKinds.PipelinePoll;

    public async Task HandleAsync(JobContext context, CancellationToken ct)
    {
        if (await processor.PollAsync(gateway, ct))
        {
            context.Then(Kind, notBefore: DateTimeOffset.UtcNow + options.Value.PollInterval);
        }
    }
}

/// <summary>Restarts the poll chain after a worker restart if tracked runs are still open.</summary>
public sealed class SchedulePipelinePollOnStart(IServiceScopeFactory scopes) : IWorkerStartupTask
{
    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineEventProcessor>().EnsurePollScheduledAsync(ct);
    }
}
