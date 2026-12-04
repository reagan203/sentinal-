using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Api;

/// <summary>`dotnet run --project src/Sentinel.Api -- migrate` or `-- seed`.</summary>
internal static class CommandLineModes
{
    private static readonly Dictionary<string, Func<IServiceProvider, CancellationToken, Task<int>>> Modes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["migrate"] = MigrateAsync,
            ["seed"] = SeedAsync,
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

    /// <summary>FR-01 demo data; idempotent. Run migrate first.</summary>
    private static async Task<int> SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await DemoSeeder.SeedAsync(sp.GetRequiredService<SentinelDbContext>(), sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<Sentinel.Contracts.IClock>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sentinel.Seed"), ct);
        return 0;
    }
}
