using Sentinel.Application.Orchestration;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Worker.Orchestration;

internal sealed partial class EfRollbackProposer(ApprovalCommands approvals, ILogger<EfRollbackProposer> logger) : IRollbackProposer
{
    private const int rbReasonMax = 1000;

    public async Task<string?> ProposeAsync(Guid serviceId, string environment, string reason, CancellationToken ct)
    {
        try
        {
            var rbProposed = await approvals.ProposeRollbackAsync(serviceId, new RollbackRequest(environment, null, reason.Length <= rbReasonMax ? reason : reason[..rbReasonMax]), ct);
            return rbProposed.Id.ToString();
        }
        catch (InvalidStateException ex)
        {
            LogNoTarget(logger, environment, ex.Message);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No automatic rollback proposed for {Environment}: {Reason}")]
    private static partial void LogNoTarget(ILogger logger, string environment, string reason);
}
