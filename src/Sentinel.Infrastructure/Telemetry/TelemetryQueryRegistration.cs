using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Telemetry;

public static class TelemetryQueryRegistration
{
    // Telemetry reads sit on the detection and verification paths: fail fast, let the caller answer Inconclusive.
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(10); // PL-19 budget
    private static readonly TimeSpan BreakerWindow = TimeSpan.FromSeconds(30);
    private const int Retries = 2;

    /// <summary>The real ITelemetryQuery: Prometheus HTTP API plus Postgres (PL-08).</summary>
    public static IServiceCollection AddSentinelTelemetryQuery(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.AddOptions<PrometheusOptions>()
            .Bind(configuration.GetSection(PrometheusOptions.SectionName))
            .Validate(o => o.BaseUrl.IsAbsoluteUri, "Sentinel:Prometheus:BaseUrl must be an absolute URL.")
            .ValidateOnStart();
        services.AddOptions<TelemetryQueryOptions>().Bind(configuration.GetSection(PrometheusOptions.SectionName));

        services.AddHttpClient(PrometheusClient.HttpClientName, (sp, http) =>
            {
                var baseUrl = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PrometheusOptions>>().Value.BaseUrl.ToString();
                http.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
            })
            .AddStandardResilienceHandler(o =>
            {
                o.AttemptTimeout.Timeout = AttemptTimeout;
                o.TotalRequestTimeout.Timeout = TotalTimeout;
                o.CircuitBreaker.SamplingDuration = BreakerWindow;
                o.Retry.MaxRetryAttempts = Retries;
            });

        services.TryAddSingleton<PrometheusClient>();
        services.TryAddSingleton<PrometheusPostgresTelemetryQuery>();
        services.TryAddSingleton<ITelemetryQuery>(sp => sp.GetRequiredService<PrometheusPostgresTelemetryQuery>());
        return services;
    }
}
