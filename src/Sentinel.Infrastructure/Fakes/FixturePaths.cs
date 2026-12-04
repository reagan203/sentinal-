namespace Sentinel.Infrastructure.Fakes;

/// <summary>Options for fixture-backed fakes (section Sentinel:Fixtures).</summary>
public sealed class FixtureOptions
{
    public const string SectionName = "Sentinel:Fixtures";

    /// <summary>Path to the fixtures folder. Empty = search upwards from the app and working directory.</summary>
    public string? Path { get; set; }

    /// <summary>Incident fixture folder name.</summary>
    public string Incident { get; set; } = "inc-1042";
}

/// <summary>Locates the repository's fixtures folder.</summary>
public static class FixturePaths
{
    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Directory.Exists(configured)
                ? Path.GetFullPath(configured)
                : throw new DirectoryNotFoundException($"Fixtures folder '{configured}' does not exist.");
        }

        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "fixtures");
                if (Directory.Exists(Path.Combine(candidate, "inc-1042")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not find a 'fixtures/inc-1042' folder; set Sentinel:Fixtures:Path.");
    }

    public static string Incident(FixtureOptions options) => Path.Combine(Resolve(options.Path), options.Incident);
}
