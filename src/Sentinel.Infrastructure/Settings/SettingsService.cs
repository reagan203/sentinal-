using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Entities;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Infrastructure.Settings;

public enum SecretState
{
    Set,
    Missing,

    /// <summary>The process that uses it has not reported.</summary>
    Unknown,
}

/// <param name="Value">What applies after the next restart.</param>
/// <param name="RunningValue">What is in use now; null when the process has not reported.</param>
/// <param name="Saved">True when it was set on the Settings page; false when it comes from the environment or is the default.</param>
public sealed record SettingDto(string Key, string Group, string Label, string Description, SettingKind Kind, IReadOnlyList<SettingHost> Hosts,
    string Value, string? RunningValue, bool Saved, bool RestartRequired, IReadOnlyList<string> Options, double? Minimum, double? Maximum,
    DateTimeOffset? UpdatedAt, string? UpdatedBy);

public sealed record SecretDto(string Key, string Label, string Variable, string Description, SettingHost Host, SecretState State);

public sealed record SettingsHostDto(SettingHost Name, bool Online, DateTimeOffset? StartedAt, DateTimeOffset? ReportedAt, bool RestartRequired, IReadOnlyList<ReportedCheck> Checks);

public sealed record SettingsDto(IReadOnlyList<SettingDto> Settings, IReadOnlyList<SecretDto> Secrets, IReadOnlyList<SettingsHostDto> Hosts);

/// <param name="Value">Null removes the saved value, so the environment's applies again.</param>
public sealed record SettingChange(string Key, string? Value);

/// <summary>Reads and changes what the Settings page shows (PL-25). The controller checks that the caller is an Approver.</summary>
public sealed partial class SettingsService(IDbContextFactory<SentinelDbContext> contexts, RunningSettings api, IClock clock, ILogger<SettingsService> logger)
{
    private const string DockerCheck = "docker";
    private const string NoWorker = "The worker has not reported yet, so this cannot be checked. Start it and try again.";

    public async Task<SettingsDto> GetAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var state = await LoadAsync(db, ct);
        var authors = state.Rows.Values.Select(r => r.UpdatedBy).OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => authors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);

        var settings = SettingsCatalog.All.Select(d =>
        {
            var row = state.Rows.GetValueOrDefault(d.Key);
            var value = state.Value(d);
            var running = d.Hosts.Select(h => state.Hosts.GetValueOrDefault(h)?.Running.GetValueOrDefault(d.Key)).OfType<string>().ToList();
            return new SettingDto(d.Key, d.Group, d.Label, d.Description, d.Kind, d.Hosts, value, running.FirstOrDefault(r => r != value) ?? running.FirstOrDefault(),
                row is not null, d.Hosts.Any(h => state.NeedsRestart(d, h)), d.Options, d.Minimum, d.Maximum, row?.UpdatedAt,
                row?.UpdatedBy is { } by ? names.GetValueOrDefault(by) : null);
        }).ToList();

        var secrets = SettingsCatalog.Secrets.Select(s => new SecretDto(s.Key, s.Label, s.Variable, s.Description, s.Host, state.Secret(s))).ToList();
        var hosts = Enum.GetValues<SettingHost>().Select(h =>
        {
            var report = state.Reports.GetValueOrDefault(h);
            var online = h == SettingHost.Api || (report is not null && clock.UtcNow - report.ReportedAt <= SettingsReporter.OnlineWithin);
            return new SettingsHostDto(h, online, report?.StartedAt, report?.ReportedAt, SettingsCatalog.For(h).Any(d => state.NeedsRestart(d, h)),
                state.Hosts.GetValueOrDefault(h)?.Checks ?? []);
        }).ToList();
        return new(settings, secrets, hosts);
    }

    /// <summary>Saves all changes or none. Returns the problems by setting key; empty when they were saved.</summary>
    public async Task<IReadOnlyDictionary<string, string>> UpdateAsync(IReadOnlyList<SettingChange> changes, Guid userId, CancellationToken ct)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var accepted = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (SettingsCatalog.Find(change.Key) is not { } definition)
            {
                problems[change.Key] = "There is no such setting.";
            }
            else if (change.Value is null)
            {
                accepted[change.Key] = null;
            }
            else if (definition.Normalise(change.Value) is { Error: { } error })
            {
                problems[change.Key] = error;
            }
            else
            {
                accepted[change.Key] = definition.Normalise(change.Value).Value;
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var state = await LoadAsync(db, ct);
        foreach (var (key, value) in accepted)
        {
            state.Pending[key] = value;
        }

        CheckRealModes(state, problems);
        if (problems.Count > 0)
        {
            return problems;
        }

        Apply(db, state.Rows, accepted, userId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("Someone else changed these settings at the same time. Load them again and retry.");
        }

        LogChanged(logger, string.Join(", ", accepted.Keys), userId);
        return problems;
    }

    private void Apply(SentinelDbContext db, Dictionary<string, SavedSetting> rows, Dictionary<string, string?> accepted, Guid userId)
    {
        var now = clock.UtcNow;
        foreach (var (key, value) in accepted)
        {
            var row = rows.GetValueOrDefault(key);
            if (value is null)
            {
                if (row is not null)
                {
                    db.Remove(row);
                }
            }
            else if (row is null)
            {
                db.Add(new SavedSetting { Key = key, Value = value, UpdatedAt = now, UpdatedBy = userId });
            }
            else if (row.Value != value)
            {
                (row.Value, row.UpdatedAt, row.UpdatedBy) = (value, now, userId);
            }
        }
    }

    /// <summary>
    /// A real adapter without its credentials makes the worker stop at start (ValidateOnStart), which would halt every
    /// incident. So the change is refused here, with the reason. Only checked when one of the values it depends on changes.
    /// </summary>
    private static void CheckRealModes(State state, Dictionary<string, string> problems)
    {
        var worker = state.Hosts.GetValueOrDefault(SettingHost.Worker);

        Check(SettingsCatalog.LlmMode, [SettingsCatalog.LlmProvider], () =>
        {
            var provider = state.Value(SettingsCatalog.LlmProvider);
            return Has(SettingsCatalog.LlmKeySecret(provider)) ? null
                : $"The worker has no {provider} API key. Set {SettingsCatalog.LlmKeyVariable(provider)}, restart the worker and try again.";
        });

        string[] app = [SettingsCatalog.GitHubAppId, SettingsCatalog.GitHubInstallationId];
        Check(SettingsCatalog.RepositoryMode, app, GitHubSignIn);
        Check(SettingsCatalog.PipelineMode, [.. app, SettingsCatalog.GitHubRepository],
            () => state.Value(SettingsCatalog.GitHubRepository).Length == 0 ? "Enter the default repository first." : GitHubSignIn());
        Check(SettingsCatalog.SandboxMode, [], () => worker!.Checks.Any(c => c is { Name: DockerCheck, Status: "Healthy" })
            ? null : "The worker cannot reach Docker, so it cannot run tests.");

        bool Has(string secret) => worker?.Secrets.GetValueOrDefault(secret) == true;

        string? GitHubSignIn() => Has(SettingsCatalog.GitHubTokenSecret) || (Has(SettingsCatalog.GitHubKeySecret)
                && state.Value(SettingsCatalog.GitHubAppId).Length > 0 && state.Value(SettingsCatalog.GitHubInstallationId).Length > 0)
            ? null
            : "The worker cannot sign in to GitHub. It needs the App ID, the installation ID and the App's private key (SENTINEL_GITHUB_PRIVATE_KEY_PATH).";

        void Check(string mode, string[] dependsOn, Func<string?> problem)
        {
            string[] inputs = [mode, .. dependsOn];
            if (state.Value(mode) == SettingsCatalog.Real && inputs.FirstOrDefault(state.Pending.ContainsKey) is { } changed
                && (worker is null ? NoWorker : problem()) is { } text)
            {
                problems[changed] = text;
            }
        }
    }

    private async Task<State> LoadAsync(SentinelDbContext db, CancellationToken ct)
    {
        var rows = await db.Settings.ToDictionaryAsync(s => s.Key, ct);
        var reports = (await db.HostReports.AsNoTracking().ToListAsync(ct))
            .Where(r => Enum.TryParse<SettingHost>(r.Host, out _)).ToDictionary(r => Enum.Parse<SettingHost>(r.Host));
        var hosts = reports.ToDictionary(r => r.Key, r => JsonSerializer.Deserialize<HostReportBody>(r.Value.Report, HostReportBody.Json)!);
        // This process knows itself, also before its first report.
        hosts[SettingHost.Api] = new(api.Base, api.Running, api.Secrets, hosts.GetValueOrDefault(SettingHost.Api)?.Checks ?? []);
        return new(rows, reports, hosts);
    }

    private sealed record State(Dictionary<string, SavedSetting> Rows, Dictionary<SettingHost, HostReport> Reports, Dictionary<SettingHost, HostReportBody> Hosts)
    {
        /// <summary>Changes being checked; they win over <see cref="Rows"/>.</summary>
        public Dictionary<string, string?> Pending { get; } = new(StringComparer.Ordinal);

        public string Value(string key) => Value(SettingsCatalog.Find(key)!);

        /// <summary>The saved value, else what the worker's environment says (it does the work), else the API's, else the default.</summary>
        public string Value(SettingDefinition d) => SavedValue(d.Key)
            ?? d.Hosts.OrderDescending().Select(h => Hosts.GetValueOrDefault(h)?.Base.GetValueOrDefault(d.Key)).FirstOrDefault(v => v is not null)
            ?? d.Default;

        public bool NeedsRestart(SettingDefinition d, SettingHost host) => Hosts.GetValueOrDefault(host) is { } report
            && report.Running.TryGetValue(d.Key, out var running) && (SavedValue(d.Key) ?? report.Base.GetValueOrDefault(d.Key)) != running;

        public SecretState Secret(SecretDefinition s) => Hosts.GetValueOrDefault(s.Host)?.Secrets is { } secrets && secrets.TryGetValue(s.Key, out var set)
            ? set ? SecretState.Set : SecretState.Missing
            : SecretState.Unknown;

        private string? SavedValue(string key) => Pending.TryGetValue(key, out var pending) ? pending : Rows.GetValueOrDefault(key)?.Value;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings changed: {Keys} by user {UserId}")]
    private static partial void LogChanged(ILogger logger, string keys, Guid userId);
}
