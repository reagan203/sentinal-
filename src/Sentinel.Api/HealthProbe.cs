namespace Sentinel.Api;

/// <summary>Self-probe for Docker healthchecks in the chiseled image (no curl): exit 0 on HTTP 200, else 1.</summary>
internal static class HealthProbe
{
    public static async Task<int> RunAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await http.GetAsync(new Uri(url));
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            await Console.Error.WriteLineAsync($"healthcheck {url}: {ex.Message}");
            return 1;
        }
    }
}
