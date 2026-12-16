namespace PaymentsApi;

/// <summary>
/// The running release. APP_VERSION (set by the deploy stacks) wins; otherwise version.txt, which cd.yml also
/// reads to tag the image, so a locally built app reports the same number.
/// </summary>
public sealed record AppVersion(string Version, string? Commit)
{
    public const string Unknown = "0.0.0-dev";

    public static AppVersion Resolve(IConfiguration configuration)
    {
        var version = configuration["APP_VERSION"];
        if (string.IsNullOrWhiteSpace(version))
        {
            var file = Path.Combine(AppContext.BaseDirectory, "version.txt");
            version = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }

        var commit = configuration["APP_COMMIT"];
        return new AppVersion(
            string.IsNullOrWhiteSpace(version) ? Unknown : version,
            string.IsNullOrWhiteSpace(commit) ? null : commit.Trim());
    }
}
