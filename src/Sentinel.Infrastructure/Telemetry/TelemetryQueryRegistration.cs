using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Telemetry;

public static class TelemetryQueryRegistration
{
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
                // Telemetry reads sit on the detection and verification paths: fail fast, let the caller answer Inconclusive.
                o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
                o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(10); // PL-19 budget
                o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
                o.Retry.MaxRetryAttempts = 2;
            });

        services.TryAddSingleton<PrometheusClient>();
        services.TryAddSingleton<PrometheusPostgresTelemetryQuery>();
        services.TryAddSingleton<ITelemetryQuery>(sp => sp.GetRequiredService<PrometheusPostgresTelemetryQuery>());
        return services;
    }
}
