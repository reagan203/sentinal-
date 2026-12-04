using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Telemetry;

/// <summary>Sentinel:Prometheus.</summary>
public sealed class PrometheusOptions
{
    public const string SectionName = "Sentinel:Prometheus";

    public Uri BaseUrl { get; set; } = new("http://localhost:9090");
}

public sealed record PromSeries(IReadOnlyDictionary<string, string> Labels, IReadOnlyList<(DateTimeOffset Timestamp, double Value)> Points);

/// <summary>
/// Client for the Prometheus HTTP API. Any transport or server failure becomes TelemetryUnavailableException.
/// Takes the factory (named client "prometheus") rather than an HttpClient so it can live in a singleton without
/// pinning one handler forever.
/// </summary>
public sealed class PrometheusClient(IHttpClientFactory factory)
{
    public const string HttpClientName = "prometheus";

    public async Task<IReadOnlyList<PromSeries>> QueryRangeAsync(string query, DateTimeOffset from, DateTimeOffset to, TimeSpan step, CancellationToken ct)
    {
        var url = $"api/v1/query_range?query={Uri.EscapeDataString(query)}&start={Unix(from)}&end={Unix(to)}&step={step.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s";
        return await SendAsync(url, ct);
    }

    public async Task<IReadOnlyList<PromSeries>> QueryAsync(string query, DateTimeOffset at, CancellationToken ct) =>
        await SendAsync($"api/v1/query?query={Uri.EscapeDataString(query)}&time={Unix(at)}", ct);

    private async Task<IReadOnlyList<PromSeries>> SendAsync(string url, CancellationToken ct)
    {
        PromResponse? body;
        try
        {
            var http = factory.CreateClient(HttpClientName);
            using var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode && (int)response.StatusCode != 400 && (int)response.StatusCode != 422)
            {
                throw new TelemetryUnavailableException($"Prometheus returned {(int)response.StatusCode}.");
            }

            body = await response.Content.ReadFromJsonAsync<PromResponse>(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { InnerException: TimeoutException } or JsonException
                                       or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            throw new TelemetryUnavailableException("Prometheus is unreachable.", ex);
        }

        if (body is null || body.Status != "success" || body.Data is null)
        {
            throw new ArgumentException($"Prometheus rejected the query: {body?.Error ?? "no body"}");
        }

        return body.Data.Result.Select(r => new PromSeries(r.Metric ?? [], Points(r))).ToList();
    }

    private static List<(DateTimeOffset, double)> Points(PromResult r)
    {
        var raw = r.Values ?? (r.Value is { } single ? [single] : []);
        var points = new List<(DateTimeOffset, double)>(raw.Count);
        foreach (var pair in raw)
        {
            var ts = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(pair[0].GetDouble() * 1000));
            var text = pair[1].GetString();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            {
                points.Add((ts, value)); // NaN/Inf dropped (e.g. histogram_quantile with no traffic)
            }
        }

        return points;
    }

    private static string Unix(DateTimeOffset t) => (t.ToUnixTimeMilliseconds() / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    private sealed record PromResponse(string Status, PromData? Data, string? Error);

    private sealed record PromData(string ResultType, List<PromResult> Result);

    private sealed record PromResult(
        Dictionary<string, string>? Metric,
        [property: JsonPropertyName("values")] List<JsonElement[]>? Values,
        [property: JsonPropertyName("value")] JsonElement[]? Value);
}
