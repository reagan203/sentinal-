using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Sentinel.Contracts;
using Sentinel.Infrastructure.GitHub;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.Infrastructure.Settings;

/// <summary>The processes that read settings. Each applies only the settings that list it.</summary>
public enum SettingHost
{
    Api,
    Worker,
}

/// <summary>How a value is written and edited. Every value is stored as text.</summary>
public enum SettingKind
{
    /// <summary>"Fake" or "Real": an adapter (Sentinel:Adapters).</summary>
    Mode,
    Choice,
    Text,
    Url,
    Number,

    /// <summary>"true" or "false".</summary>
    Toggle,

    /// <summary>Comma-separated; may be empty.</summary>
    List,
}

/// <summary>One setting an Approver may change on the Settings page (PL-25).</summary>
/// <param name="Key">Public name in the API and the Settings table.</param>
/// <param name="ConfigKeys">Configuration keys it is read from, first non-empty wins. A saved value is written to <see cref="WriteKeys"/>.</param>
public sealed record SettingDefinition(string Key, string Group, string Label, string Description, SettingKind Kind, IReadOnlyList<SettingHost> Hosts,
    string Default, params string[] ConfigKeys)
{
    public IReadOnlyList<string> Options { get; init; } = [];
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public bool WholeNumber { get; init; } = true;
    public Regex? Pattern { get; init; }

    /// <summary>Said when <see cref="Pattern"/> does not match.</summary>
    public string PatternMessage { get; init; } = "This value is not valid.";

    /// <summary>Default: the first configuration key, or for a list <see cref="SettingsCatalog.SavedListKey"/>.</summary>
    public IReadOnlyList<string>? WriteTo { get; init; }

    public Func<string, string> ToConfig { get; init; } = v => v;
    public Func<string, string> FromConfig { get; init; } = v => v;

    public IReadOnlyList<string> WriteKeys => WriteTo ?? [Kind == SettingKind.List ? SettingsCatalog.SavedListKey(ConfigKeys[0]) : ConfigKeys[0]];

    /// <summary>What this configuration says, without judging it: an operator's own value is shown as it is.</summary>
    public string Read(IConfiguration configuration)
    {
        if (Kind == SettingKind.List)
        {
            return string.Join(", ", SettingsCatalog.ReadList(configuration, ConfigKeys[0]));
        }

        var raw = ConfigKeys.Select(k => configuration[k]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (raw is null)
        {
            return Default;
        }

        var value = FromConfig(raw.Trim());
        return Normalise(value).Value ?? value;
    }

    /// <summary>The value in its stored form, or why it is not allowed.</summary>
    public (string? Value, string? Error) Normalise(string input)
    {
        var value = input.Trim();
        if (value.Length > SettingsCatalog.MaxValueLength)
        {
            return (null, $"At most {SettingsCatalog.MaxValueLength} characters.");
        }

        switch (Kind)
        {
            case SettingKind.Mode or SettingKind.Choice:
                var option = Options.FirstOrDefault(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase));
                return option is null ? (null, $"Choose one of: {string.Join(", ", Options)}.") : (option, null);
            case SettingKind.Toggle:
                return bool.TryParse(value, out var on) ? (on ? "true" : "false", null) : (null, "Must be true or false.");
            case SettingKind.Number:
                return double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    && number >= Minimum && number <= Maximum && (!WholeNumber || Math.Floor(number) == number)
                    ? (number.ToString(CultureInfo.InvariantCulture), null)
                    : (null, FormattableString.Invariant($"Enter a {(WholeNumber ? "whole " : string.Empty)}number from {Minimum} to {Maximum}."));
            case SettingKind.Url:
                return Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.UserInfo.Length == 0
                    ? (value, null)
                    : (null, "Enter a full http or https address without a user name or password.");
            case SettingKind.List:
                var items = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return items.All(i => Pattern?.IsMatch(i) ?? true) ? (string.Join(", ", items), null) : (null, PatternMessage);
            default:
                return Pattern?.IsMatch(value) ?? true ? (value, null) : (null, PatternMessage);
        }
    }
}

/// <summary>A secret that stays in the environment. Only whether it is set is ever reported, never its value.</summary>
public sealed record SecretDefinition(string Key, string Label, string Variable, string Description, SettingHost Host, Func<IConfiguration, bool> IsSet);

/// <summary>
/// PL-25: everything the Settings page shows. An allow-list on purpose. Secrets are not in it, and neither are the
/// addresses secrets are sent to (GitHub's and the AI vendors' API endpoints) nor the Docker endpoint: changing one of
/// those from a browser would hand the secret, or the machine, to someone else.
/// </summary>
public static partial class SettingsCatalog
{
    public const int MaxValueLength = 500;
    public const string Fake = nameof(AdapterMode.Fake);
    public const string Real = nameof(AdapterMode.Real);

    public const string TelemetryMode = "telemetry.mode";
    public const string PrometheusUrl = "prometheus.url";
    public const string VerifierMode = "verifier.mode";
    public const string RepositoryMode = "repository.mode";
    public const string PipelineMode = "pipeline.mode";
    public const string GitHubRepository = "github.repository";
    public const string GitHubBaseBranch = "github.baseBranch";
    public const string GitHubAppId = "github.appId";
    public const string GitHubInstallationId = "github.installationId";
    public const string SandboxMode = "sandbox.mode";
    public const string SandboxMemory = "sandbox.memoryMb";
    public const string SandboxCpus = "sandbox.cpus";
    public const string SandboxTimeout = "sandbox.timeoutSeconds";
    public const string LlmMode = "llm.mode";
    public const string LlmProvider = "llm.provider";
    public const string RegistrationEnabled = "auth.registrationEnabled";
    public const string RegistrationDomains = "auth.registrationEmailDomains";

    public const string GitHubKeySecret = "github.privateKey";
    public const string GitHubTokenSecret = "github.token";

    /// <summary>AI vendors as in Sentinel:Llm:Provider; each one's key and model are in the section Sentinel:{vendor}.</summary>
    public static readonly IReadOnlyList<string> LlmProviders = ["Gemini", "Anthropic", "OpenAI"];

    private const string Telemetry = "Telemetry";
    private const string GitHub = "GitHub";
    private const string Sandbox = "Sandbox";
    private const string AiModel = "AI model";
    private const string SignUp = "Sign-up";

    private static readonly SettingHost[] Api = [SettingHost.Api];
    private static readonly SettingHost[] Worker = [SettingHost.Worker];
    private static readonly SettingHost[] Both = [SettingHost.Api, SettingHost.Worker];

    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        Mode(TelemetryMode, Telemetry, "Telemetry", "Simulated reads a recorded incident. Real reads metrics from Prometheus, and the logs and traces sent to Sentinel.", Both, "Telemetry"),
        new(PrometheusUrl, Telemetry, "Prometheus address", "Where Sentinel reads metrics, as seen from the API and the worker.", SettingKind.Url, Both, "http://localhost:9090", "Sentinel:Prometheus:BaseUrl"),
        Mode(VerifierMode, Telemetry, "Recovery checks", "Simulated reports a fixed result. Real compares live metrics before and after a deployment.", Both, "Verifier"),

        Mode(RepositoryMode, GitHub, "Reading code", "Simulated reads a recorded copy. Real reads files and commits from GitHub.", Worker, "Repository"),
        Mode(PipelineMode, GitHub, "Pull requests and deployments", "Simulated plays them without GitHub. Real opens pull requests and starts workflows.", Worker, "Pipeline"),
        new(GitHubRepository, GitHub, "Default repository", "Used when a service names no repository, for example acme/payments.", SettingKind.Text, Worker, string.Empty, "SENTINEL_GITHUB_REPOSITORY", "Sentinel:GitHub:Repository")
            { Pattern = RepositoryPattern(), PatternMessage = "Enter it as owner/name." },
        new(GitHubBaseBranch, GitHub, "Base branch", "Fix pull requests target it, and workflows start on it.", SettingKind.Text, Worker, new GitHubOptions().BaseBranch, "Sentinel:GitHub:BaseBranch")
            { Pattern = BranchPattern(), PatternMessage = "Enter a branch name, such as main." },
        new(GitHubAppId, GitHub, "GitHub App ID", "The number on the App's settings page.", SettingKind.Text, Worker, string.Empty, "SENTINEL_GITHUB_APP_ID", "Sentinel:GitHub:AppId")
            { Pattern = IdPattern(), PatternMessage = "Enter the number only." },
        new(GitHubInstallationId, GitHub, "Installation ID", "The number at the end of the installation's address on GitHub.", SettingKind.Text, Worker, string.Empty, "SENTINEL_GITHUB_INSTALLATION_ID", "Sentinel:GitHub:InstallationId")
            { Pattern = IdPattern(), PatternMessage = "Enter the number only." },

        Mode(SandboxMode, Sandbox, "Testing fixes", "Simulated replays recorded results. Real runs the tests in a locked-down Docker container.", Worker, "Sandbox")
            with { WriteTo = [AdapterKey("Sandbox"), AdapterKey("Workspace")] },
        new(SandboxMemory, Sandbox, "Memory (MB)", "For one test run.", SettingKind.Number, Worker, Text(SandboxOptions.MaxMemoryMb), "Sentinel:Sandbox:MemoryMb")
            { Minimum = SandboxOptions.MinMemoryMb, Maximum = SandboxOptions.MaxMemoryMb },
        new(SandboxCpus, Sandbox, "CPUs", "For one test run.", SettingKind.Number, Worker, Text(SandboxOptions.MaxCpus), "Sentinel:Sandbox:Cpus")
            { Minimum = SandboxOptions.MinCpus, Maximum = SandboxOptions.MaxCpus, WholeNumber = false },
        new(SandboxTimeout, Sandbox, "Time limit (seconds)", "The longest one test run may take.", SettingKind.Number, Worker, Text(SandboxOptions.MaxRunTimeout.TotalSeconds), "Sentinel:Sandbox:RunTimeout")
        {
            Minimum = SandboxOptions.MinRunTimeout.TotalSeconds,
            Maximum = SandboxOptions.MaxRunTimeout.TotalSeconds,
            ToConfig = v => TimeSpan.FromSeconds(double.Parse(v, CultureInfo.InvariantCulture)).ToString("c", CultureInfo.InvariantCulture),
            FromConfig = v => TimeSpan.TryParse(v, CultureInfo.InvariantCulture, out var t) ? Text(t.TotalSeconds) : v,
        },

        Mode(LlmMode, AiModel, "AI answers", "Simulated replays recorded answers. Real calls the provider below, which costs money.", Worker, "Llm"),
        new(LlmProvider, AiModel, "Provider", "Its API key must be set on the worker.", SettingKind.Choice, Worker, LlmProviders[0], "Sentinel:Llm:Provider") { Options = LlmProviders },
        Model("Gemini", "gemini-3.8-flash"),
        Model("Anthropic", "claude-sonnet-5-5"),
        Model("OpenAI", "gpt-4o-mini"),

        new(RegistrationEnabled, SignUp, "Anyone can sign up", "New accounts are Viewers: they can read every incident. When off, an Approver adds people.", SettingKind.Toggle, Api, "true", "Sentinel:Auth:RegistrationEnabled"),
        new(RegistrationDomains, SignUp, "Allowed email domains", "Separate them with commas. Empty allows every domain. Addresses are not verified.", SettingKind.List, Api, string.Empty, "Sentinel:Auth:RegistrationEmailDomains")
            { Pattern = DomainPattern(), PatternMessage = "Enter domains such as acme.com, separated by commas." },
    ];

    public static readonly IReadOnlyList<SecretDefinition> Secrets =
    [
        new(GitHubKeySecret, "GitHub App private key", "SENTINEL_GITHUB_PRIVATE_KEY_PATH", "Signs Sentinel in to GitHub. The worker must be able to read the file.", SettingHost.Worker,
            c => First(c, "SENTINEL_GITHUB_PRIVATE_KEY_PATH", "Sentinel:GitHub:PrivateKeyPath") is { } path && File.Exists(path)),
        new(GitHubTokenSecret, "GitHub token", "SENTINEL_GITHUB_TOKEN", "For development, instead of the GitHub App.", SettingHost.Worker,
            c => First(c, "SENTINEL_GITHUB_TOKEN", "Sentinel:GitHub:Token") is not null),
        new("github.webhookSecret", "GitHub webhook secret", "SENTINEL_GITHUB_WEBHOOK_SECRET", "Checks that a webhook really comes from GitHub.", SettingHost.Api,
            c => First(c, "SENTINEL_GITHUB_WEBHOOK_SECRET", "Sentinel:GitHub:WebhookSecret") is not null),
        .. LlmProviders.Select(p => new SecretDefinition(LlmKeySecret(p), $"{p} API key", LlmKeyVariable(p), $"Needed when AI answers are real and the provider is {p}.", SettingHost.Worker,
            c => First(c, $"Sentinel:{p}:cfgApiKey") is not null)),
        new("auth.jwtKey", "Sign-in key", "SENTINEL_JWT_KEY", "Signs the sessions of everyone who signs in.", SettingHost.Api,
            c => First(c, "SENTINEL_JWT_KEY", "Sentinel:Auth:JwtKey") is not null),
        new("auth.pipelineToken", "Pipeline token", "SENTINEL_PIPELINE_TOKEN", "Lets the deployment workflow report to Sentinel.", SettingHost.Api,
            c => First(c, "SENTINEL_PIPELINE_TOKEN", "Sentinel:Auth:PipelineToken") is not null),
        new("ingest.collectorToken", "Collector token", "COLLECTOR_TOKEN", "Lets the OpenTelemetry Collector send logs and traces.", SettingHost.Api,
            c => First(c, "Sentinel:Ingest:CollectorToken") is not null),
    ];

    /// <summary>
    /// Where a saved list goes. It needs a key of its own: a saved empty list must win over the environment's list, while an
    /// empty variable in the environment must not hide the list next to it (that would open sign-up to every domain).
    /// </summary>
    public static string SavedListKey(string key) => $"{key}Saved";

    /// <summary>A list: the saved one, else one comma-separated value, else key:0, key:1 and so on.</summary>
    public static string[] ReadList(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        var text = configuration[SavedListKey(key)] ?? (string.IsNullOrWhiteSpace(section.Value) ? null : section.Value);
        return text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? section.Get<string[]>() ?? [];
    }

    public static string LlmKeySecret(string provider) => $"llm.{provider.ToLowerInvariant()}Key";

    /// <summary>The .env name deploy/compose.ai.yml passes on.</summary>
    public static string LlmKeyVariable(string provider) => $"{provider.ToUpperInvariant()}_API_KEY";

    public static SettingDefinition? Find(string? key) => All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    public static IEnumerable<SettingDefinition> For(SettingHost host) => All.Where(d => d.Hosts.Contains(host));

    private static string AdapterKey(string adapter) => $"{SentinelAdapterOptions.SectionName}:{adapter}";

    private static SettingDefinition Mode(string key, string group, string label, string description, IReadOnlyList<SettingHost> hosts, string adapter) =>
        new(key, group, label, description, SettingKind.Mode, hosts, Fake, AdapterKey(adapter)) { Options = [Fake, Real] };

    private static SettingDefinition Model(string provider, string standard) =>
        new($"llm.{provider.ToLowerInvariant()}Model", AiModel, $"{provider} model", $"The model to call when the provider is {provider}.", SettingKind.Text, Worker, standard, $"Sentinel:{provider}:cfgModel")
            { Pattern = ModelPattern(), PatternMessage = "Enter the model's name as the provider writes it." };

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? First(IConfiguration configuration, params string[] keys) =>
        keys.Select(k => configuration[k]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+)?\z")]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"^(?!.*(\.\.|//))[A-Za-z0-9_][A-Za-z0-9._/-]*\z")]
    private static partial Regex BranchPattern();

    [GeneratedRegex(@"^[0-9]{0,18}\z")]
    private static partial Regex IdPattern();

    // No slash: the Gemini client puts the name in the request path.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:-]*\z")]
    private static partial Regex ModelPattern();

    [GeneratedRegex(@"^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}\z", RegexOptions.IgnoreCase)]
    private static partial Regex DomainPattern();
}
