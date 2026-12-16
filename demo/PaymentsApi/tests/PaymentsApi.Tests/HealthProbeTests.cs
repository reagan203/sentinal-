using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using PaymentsApi.Operations;

namespace PaymentsApi.Tests;

/// <summary>The image has no curl, so the deploy stacks' healthcheck runs the app's own probe.</summary>
public sealed class HealthProbeTests
{
    [Theory]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Unit")]
    [InlineData(HttpStatusCode.OK, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1)]
    public async Task RunAsync_AppAnswers_ExitCodeFollowsTheStatus(HttpStatusCode status, int expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/health", () => Results.StatusCode((int)status));
        await app.StartAsync(TestContext.Current.CancellationToken);

        (await HealthProbe.RunAsync($"{app.Urls.Single()}/health")).ShouldBe(expected);
    }

    [Theory]
    [Trait("Id", "UI-T08")]
    [Trait("Category", "Unit")]
    [InlineData("http://127.0.0.1:1/health")]
    [InlineData("not a url")]
    public async Task RunAsync_NothingAnswers_Returns1(string url) => (await HealthProbe.RunAsync(url)).ShouldBe(1);
}
