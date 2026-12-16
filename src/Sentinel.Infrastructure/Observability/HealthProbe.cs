namespace Sentinel.Infrastructure.Observability;

/// <summary>
/// `dotnet Sentinel.*.dll healthcheck [url]` for the compose healthchecks (the chiseled images have no curl): exit 0 when
/// the URL answers 2xx, else 1.
/// </summary>
public static class HealthProbe
{
    /// <summary>The first command-line argument that asks for a probe instead of a normal start.</summary>
    public const string Command = "healthcheck";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static bool IsRequested(string[] args) => args.Length > 0 && string.Equals(args[0], Command, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(string[] args, string defaultUrl)
    {
        var url = args.Length > 1 ? args[1] : defaultUrl;
        try
        {
            using var http = new HttpClient { Timeout = Timeout };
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
