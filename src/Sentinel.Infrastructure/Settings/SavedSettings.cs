using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Sentinel.Infrastructure.Settings;

/// <summary>Sentinel:Settings. How a process reads the saved settings when it starts.</summary>
public sealed class SavedSettingsOptions
{
    public const string SectionName = "Sentinel:Settings";

    /// <summary>False ignores everything saved on the Settings page: the way back when a saved value keeps a process from starting.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How long to wait for the database before giving up.</summary>
    public TimeSpan LoadTimeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>What one process started with. Never a secret's value; <see cref="Secrets"/> only says which are set.</summary>
/// <param name="Base">The values its own environment and appsettings give, without anything saved.</param>
/// <param name="Running">The values in use.</param>
public sealed record RunningSettings(SettingHost Host, IReadOnlyDictionary<string, string> Base, IReadOnlyDictionary<string, string> Running,
    IReadOnlyDictionary<string, bool> Secrets, bool Enabled, string? LoadError);

public static class SavedSettings
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Puts the settings saved on the Settings page (PL-25) on top of the environment and appsettings. Call it first, before
    /// anything reads the configuration: adapters are chosen while services are registered. They are read once, so a
    /// change needs a restart. Without a configured connection string there is nothing to read.
    /// <para>When the database stays away, the API starts with its own environment, so /health can say why, and with
    /// sign-up off, because "off" may be what was saved. The worker does not start: it could run a live pipeline that was
    /// set to simulated.</para>
    /// </summary>
    public static async Task<RunningSettings> AddSavedSettingsAsync(this IHostApplicationBuilder builder, SettingHost host, CancellationToken ct = default)
    {
        var configuration = builder.Configuration;
        var definitions = SettingsCatalog.For(host).ToList();
        var own = definitions.ToDictionary(d => d.Key, d => d.Read(configuration));
        var options = configuration.GetSection(SavedSettingsOptions.SectionName).Get<SavedSettingsOptions>() ?? new();
        var connection = configuration.GetConnectionString("Sentinel") ?? configuration["SENTINEL_DB"];

        string? error = null;
        if (options.Enabled && !string.IsNullOrWhiteSpace(connection))
        {
            (var saved, error) = await ReadAsync(connection, options.LoadTimeout, ct);
            if (error is not null && host == SettingHost.Worker)
            {
                throw new InvalidOperationException($"The saved settings could not be read from the database ({error}). "
                    + "Start Postgres and try again, or set Sentinel__Settings__Enabled=false to start without them.");
            }

            configuration.AddInMemoryCollection(error is null ? Overrides(definitions, saved) : [new("Sentinel:Auth:RegistrationEnabled", "false")]);
        }

        var running = new RunningSettings(host, own, definitions.ToDictionary(d => d.Key, d => d.Read(configuration)),
            SettingsCatalog.Secrets.Where(s => s.Host == host).ToDictionary(s => s.Key, s => s.IsSet(configuration)), options.Enabled, error);
        builder.Services.AddSingleton(running);
        builder.Services.AddHostedService<SettingsReporter>();
        return running;
    }

    /// <summary>Configuration keys for the saved values. One that is no longer allowed is left out, so it cannot stop the process.</summary>
    internal static IEnumerable<KeyValuePair<string, string?>> Overrides(IEnumerable<SettingDefinition> definitions, IReadOnlyDictionary<string, string> saved) =>
        from definition in definitions
        where saved.ContainsKey(definition.Key)
        let value = definition.Normalise(saved[definition.Key]).Value
        where value is not null
        from key in definition.WriteKeys
        select new KeyValuePair<string, string?>(key, definition.ToConfig(value));

    private static async Task<(IReadOnlyDictionary<string, string> Saved, string? Error)> ReadAsync(string connection, TimeSpan timeout, CancellationToken ct)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var saved = new Dictionary<string, string>(StringComparer.Ordinal);
                await using var db = new NpgsqlConnection(connection);
                await db.OpenAsync(ct);
                await using var command = new NpgsqlCommand("""SELECT "Key", "Value" FROM "Settings" """, db);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    saved[reader.GetString(0)] = reader.GetString(1);
                }

                return (saved, null);
            }
            catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidCatalogName)
            {
                return (new Dictionary<string, string>(), null); // nothing can have been saved before the first migration
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException or SocketException)
            {
                if (waited.Elapsed >= timeout)
                {
                    return (new Dictionary<string, string>(), ex.GetType().Name);
                }
            }

            await Task.Delay(RetryEvery, ct);
        }
    }
}
