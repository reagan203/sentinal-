using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sentinel.Infrastructure.Sandbox;

namespace Sentinel.UnitTests.Sandbox;

/// <summary>PL-24: the sandbox limits can be lowered, never raised above 1 GB / 2 CPU / 180 s.</summary>
[Trait("Id", "PL-24")]
[Trait("Category", "Unit")]
public sealed class SandboxLimitsTests
{
    [Fact]
    public void Limits_NothingConfigured_AreTheDesignRule()
    {
        var options = Bind([]);

        options.MemoryMb.ShouldBe(1024);
        options.Cpus.ShouldBe(2);
        options.RunTimeout.ShouldBe(TimeSpan.FromSeconds(180));
    }

    [Theory]
    [InlineData("MemoryMb", "512")]
    [InlineData("Cpus", "0.5")]
    [InlineData("RunTimeout", "00:01:00")]
    public void Limits_Lowered_AreAccepted(string key, string value) => Should.NotThrow(() => Bind(new() { [key] = value }));

    [Theory]
    [InlineData("MemoryMb", "1025")]
    [InlineData("MemoryMb", "0")]
    [InlineData("Cpus", "2.1")]
    [InlineData("Cpus", "0")]
    [InlineData("Cpus", "NaN")]
    [InlineData("RunTimeout", "00:03:01")]
    [InlineData("RunTimeout", "00:00:00")]
    public void Limits_RaisedOrUnusable_AreRefused(string key, string value) =>
        Should.Throw<OptionsValidationException>(() => Bind(new() { [key] = value })).Message.ShouldContain("never raised");

    [Theory]
    [InlineData(0, 120)]
    [InlineData(60, 60)]
    [InlineData(600, 120)]
    public void TimeoutFor_AnyRequest_NeverExceedsTheLimit(int requestedSeconds, int expectedSeconds) =>
        DockerSandboxRunner.TimeoutFor(TimeSpan.FromSeconds(requestedSeconds), new SandboxOptions { RunTimeout = TimeSpan.FromSeconds(120) })
            .ShouldBe(TimeSpan.FromSeconds(expectedSeconds));

    private static SandboxOptions Bind(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => $"{SandboxOptions.SectionName}:{s.Key}", s => s.Value)).Build();
        using var services = new ServiceCollection().AddSentinelSandboxRunner(configuration).BuildServiceProvider();
        return services.GetRequiredService<IOptions<SandboxOptions>>().Value;
    }
}
