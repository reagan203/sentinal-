using Sentinel.Infrastructure.Fakes;

namespace Sentinel.ContractTests;

internal static class TestFixtures
{
    public static string IncidentDir => FixturePaths.Incident(new FixtureOptions());

    public static string RepoRoot => Path.GetDirectoryName(FixturePaths.Resolve(null))!;
}
