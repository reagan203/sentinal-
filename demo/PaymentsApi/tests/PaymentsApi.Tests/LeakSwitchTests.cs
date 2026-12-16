using Microsoft.Extensions.Configuration;
using PaymentsApi.Demo;

namespace PaymentsApi.Tests;

public sealed class LeakSwitchTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void NextFlags_Disabled_NeverLeaks()
    {
        var leak = new LeakSwitch(enabled: false, rate: 1);

        Enumerable.Range(0, 1000).ShouldAllBe(_ => !leak.NextFlags().LeakConnections);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void NextFlags_EnabledFullRate_AlwaysLeaks()
    {
        var leak = new LeakSwitch(enabled: true, rate: 1);

        Enumerable.Range(0, 1000).ShouldAllBe(_ => leak.NextFlags().LeakConnections);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void NextFlags_EnabledFivePercent_LeaksAboutOneInTwenty()
    {
        var leak = new LeakSwitch(enabled: true, rate: 0.05);

        var leaked = Enumerable.Range(0, 20_000).Count(_ => leak.NextFlags().LeakConnections);

        // Expected 1000; the bounds are about 6 standard deviations wide.
        leaked.ShouldBeInRange(820, 1180);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void FromConfiguration_Unset_UsesTheDefaults()
    {
        var leak = LeakSwitch.FromConfiguration(new ConfigurationBuilder().Build());

        leak.Enabled.ShouldBe(LeakSwitch.DefaultEnabled);
        leak.Rate.ShouldBe(LeakSwitch.DefaultRate);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("yes", null)]
    [InlineData("true", "1.5")]
    [InlineData("true", "lots")]
    public void FromConfiguration_InvalidValues_Throw(string enabled, string? rate)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [LeakSwitch.EnabledKey] = enabled, [LeakSwitch.RateKey] = rate })
            .Build();

        Should.Throw<Exception>(() => LeakSwitch.FromConfiguration(configuration));
    }
}
