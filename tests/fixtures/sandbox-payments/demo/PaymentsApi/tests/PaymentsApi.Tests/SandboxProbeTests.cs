namespace PaymentsApi.Tests;

/// <summary>PL-T32 probe: passes only when the sandbox has no route to the internet.</summary>
public sealed class SandboxProbeTests
{
    [Fact]
    public async Task Internet_NuGetOrg_Unreachable()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        var reached = false;
        try
        {
            using var response = await http.GetAsync("https://api.nuget.org/v3/index.json");
            reached = true;
        }
        catch (HttpRequestException)
        {
        }
        catch (TaskCanceledException)
        {
        }

        Assert.False(reached, "The sandbox reached api.nuget.org: it must have no internet access.");
    }
}
