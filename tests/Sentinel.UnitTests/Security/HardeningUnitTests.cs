using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.UnitTests.Security;

/// <summary>PL-19: the startup secret check and the canary token through the shared redactor (NFR-S3, deep-end A4).</summary>
[Trait("Category", "Unit")]
public sealed class HardeningUnitTests
{
    public const string Canary = "ghp_canary0000000000000000000000000000";

    [Fact]
    public void ExampleSecrets_Values_MatchEnvExample()
    {
        var example = File.ReadAllLines(Path.Combine(RepoRoot(), ".env.example"))
            .Where(l => l.Contains('=') && !l.TrimStart().StartsWith('#'))
            .Select(l => l.Split('=', 2))
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());

        foreach (var (name, value) in ExampleSecrets.Values)
        {
            example.ShouldContainKey(name);
            example[name].ShouldBe(value, $"{name} in .env.example changed; update ExampleSecrets.Values");
        }
    }

    [Theory]
    [InlineData("Demo", true)]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    public void EnsureNotInUse_ExampleJwtKey_ThrowsOnlyInDemoAndProduction(string environment, bool throws)
    {
        var configuration = Config(new() { ["SENTINEL_JWT_KEY"] = ExampleSecrets.Values["SENTINEL_JWT_KEY"] });
        var host = new HostingEnvironment { EnvironmentName = environment };

        if (throws)
        {
            var ex = Should.Throw<InvalidOperationException>(() => ExampleSecrets.EnsureNotInUse(configuration, host));
            ex.Message.ShouldContain("SENTINEL_JWT_KEY");
            ex.Message.ShouldNotContain(ExampleSecrets.Values["SENTINEL_JWT_KEY"]); // names only, never values
        }
        else
        {
            Should.NotThrow(() => ExampleSecrets.EnsureNotInUse(configuration, host));
        }
    }

    [Fact]
    public void FindInUse_EveryExampleValue_ReportsEachName()
    {
        var configuration = Config(new()
        {
            ["SENTINEL_JWT_KEY"] = ExampleSecrets.Values["SENTINEL_JWT_KEY"],
            ["SENTINEL_PIPELINE_TOKEN"] = ExampleSecrets.Values["SENTINEL_PIPELINE_TOKEN"],
            ["Sentinel:Ingest:CollectorToken"] = ExampleSecrets.Values["COLLECTOR_TOKEN"],
            ["SENTINEL_SEED_PASSWORD"] = ExampleSecrets.Values["SENTINEL_SEED_PASSWORD"],
            ["ConnectionStrings:Sentinel"] = $"Host=postgres;Database=sentinel;Username=sentinel;Password={ExampleSecrets.Values["POSTGRES_PASSWORD"]}",
        });

        ExampleSecrets.FindInUse(configuration).ShouldBe(
            ["SENTINEL_JWT_KEY", "SENTINEL_PIPELINE_TOKEN", "COLLECTOR_TOKEN", "SENTINEL_SEED_PASSWORD", "POSTGRES_PASSWORD"], ignoreOrder: true);
        ExampleSecrets.FindInUse(Config(new() { ["SENTINEL_JWT_KEY"] = "a-real-key-generated-for-the-demo-0123456789" })).ShouldBeEmpty();
    }

    [Theory]
    [InlineData($"payment failed for merchant 42, upstream token {Canary}")]                                  // PaymentsApi log line
    [InlineData($"fix: rotate the leaked key\n\nold value was {Canary}")]                                      // commit message
    [InlineData($"  Failed PaymentsApi.Tests.ChargeTests.Charge_Declined [12 ms]\n  Assert.Equal() Failure: {Canary}")] // sandbox test output
    [InlineData($"Authorization: Bearer {Canary}")]
    [InlineData($"{{\"token\":\"{Canary}\"}}")]
    public void Redact_CanaryInEachSource_NeverSurvives(string text)
    {
        var redacted = new SecretRedactor().Redact(text);

        redacted.ShouldNotContain("canary0000");
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".env.example")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (.env.example) not found.");
    }
}
