using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Api;

/// <summary>`dotnet run --project src/Sentinel.Api -- migrate`, `-- seed` or `-- demo-reset`.</summary>
internal static class CommandLineModes
{
    private static readonly Dictionary<string, Func<IServiceProvider, CancellationToken, Task<int>>> Modes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["migrate"] = MigrateAsync,
            ["seed"] = SeedAsync,
            ["demo-reset"] = DemoResetAsync,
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

    /// <summary>
    /// PL-20: truncate runtime state, re-seed, and print one machine-readable line for the reset scripts:
    /// DEMO-RESET {"productionImageTag":"...","productionVersion":"...","truncated":n}
    /// </summary>
    private static async Task<int> DemoResetAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<SentinelDbContext>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sentinel.DemoReset");
        var result = await DemoReset.ResetAsync(db, logger, ct);
        db.ChangeTracker.Clear();
        await DemoSeeder.SeedAsync(db, sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<Sentinel.Contracts.IClock>(), logger, ct);
        Console.Out.WriteLine("DEMO-RESET " + System.Text.Json.JsonSerializer.Serialize(new
        {
            productionImageTag = result.ProductionImageTag,
            productionVersion = result.ProductionVersion,
            truncated = result.TruncatedTables.Count,
        }));
        return 0;
    }
}
