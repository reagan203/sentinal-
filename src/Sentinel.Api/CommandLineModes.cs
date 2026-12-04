using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Api;

/// <summary>`dotnet run --project src/Sentinel.Api -- migrate|seed`.</summary>
internal static class CommandLineModes
{
    private static readonly Dictionary<string, Func<IServiceProvider, CancellationToken, Task<int>>> Modes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["migrate"] = MigrateAsync,
        };

    public static bool TryGet(string arg, out Func<IServiceProvider, CancellationToken, Task<int>> mode) =>
        Modes.TryGetValue(arg, out mode!);

    public static void Register(string name, Func<IServiceProvider, CancellationToken, Task<int>> mode) => Modes[name] = mode;

    private static async Task<int> MigrateAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SentinelDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Sentinel.Migrate");
        await DatabaseMigrator.MigrateAsync(db, logger, ct);
        return 0;
    }
}
