using System.Text.RegularExpressions;

namespace Sentinel.UnitTests.Telemetry;

/// <summary>Deep-end T10: metric tags must be bounded (route template, status code, environment). Never ids.</summary>
public sealed partial class MetricCardinalityTests
{
    private static readonly string[] Forbidden = ["payment_id", "payment.id", "user_id", "user.id", "order_id", "order.id", "request_id", "request.id", "email", "customer_id", "incident_id", "trace_id"];

    [Fact]
    [Trait("Category", "Unit")]
    public void MetricTags_InSourceAndDemo_UseNoUnboundedNames()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        foreach (var dir in new[] { Path.Combine(root, "src"), Path.Combine(root, "demo", "PaymentsApi") }.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (Match m in TagUsage().Matches(lines[i]))
                    {
                        var tag = m.Groups["tag"].Value.ToLowerInvariant();
                        if (Forbidden.Contains(tag))
                        {
                            offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {tag}");
                        }
                    }
                }
            }
        }

        offenders.ShouldBeEmpty($"Unbounded metric tags (deep-end T10):{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    [Theory]
    [InlineData("""tags.Add("payment_id", id);""")]
    [InlineData("""new TagList { { "user_id", user } }""")]
    [InlineData("""new KeyValuePair<string, object?>("order.id", order)""")]
    [InlineData("""activityTags.AddTag("email", email);""")]
    [Trait("Category", "Unit")]
    public void TagUsagePattern_KnownBadShapes_AreDetected(string line) =>
        TagUsage().Matches(line).Select(m => m.Groups["tag"].Value).ShouldContain(t => Forbidden.Contains(t));

    [GeneratedRegex("""(?:AddTag|\.Add|TagList\s*\{\s*\{|KeyValuePair<string,\s*object\??>)\s*\(?\s*"(?<tag>[A-Za-z_.]+)"\s*,""")]
    private static partial Regex TagUsage();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sentinel.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found above the test binaries.");
    }
}
