namespace PaymentsApi.Operations;

/// <summary>
/// `dotnet PaymentsApi.dll healthcheck [url]` for the deploy stacks' healthcheck, so the image needs no curl:
/// exit code 0 when the running app answers with success, else 1.
/// </summary>
public static class HealthProbe
{
    public const string Command = "healthcheck";
    public const string DefaultUrl = "http://localhost:8080/health";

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
