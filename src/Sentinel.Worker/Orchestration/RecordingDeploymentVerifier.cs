using Microsoft.EntityFrameworkCore;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Infrastructure.Deployments;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Worker.Orchestration;

/// <summary>
/// Stores every Passed or Failed verdict the worker acts on (PL-24). Before, only a GET of the verification stored one, so
/// a release nobody looked at stayed unverified and could not be a rollback target. A verdict already stored is kept.
/// </summary>
public sealed class RecordingDeploymentVerifier(IDeploymentVerifier inner, IDbContextFactory<SentinelDbContext> contexts, IClock clock) : IDeploymentVerifier
{
    public async Task<VerificationResult> VerifyAsync(Guid deploymentId, CancellationToken ct)
    {
        var result = await inner.VerifyAsync(deploymentId, ct);
        if (result.Result is VerificationResultKind.Passed or VerificationResultKind.Failed)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await DeploymentVerdicts.StoreAsync(db, deploymentId, result, clock.UtcNow, ct);
        }

        return result;
    }

    /// <summary>Wraps the registered verifier, real or fake, keeping its own lifetime and construction.</summary>
    internal static void Wrap(IServiceCollection services)
    {
        if (services.LastOrDefault(d => d.ServiceType == typeof(IDeploymentVerifier) && !d.IsKeyedService) is not { } registered)
        {
            return;
        }

        services.Remove(registered);
        services.Add(ServiceDescriptor.Describe(typeof(IDeploymentVerifier), sp => new RecordingDeploymentVerifier(
            (IDeploymentVerifier)(registered.ImplementationInstance ?? registered.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!)),
            sp.GetRequiredService<IDbContextFactory<SentinelDbContext>>(), sp.GetRequiredService<IClock>()), registered.Lifetime));
    }
}
