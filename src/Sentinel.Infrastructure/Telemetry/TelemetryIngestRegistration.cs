using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentinel.Infrastructure.Telemetry.Otlp;
using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.Infrastructure.Telemetry;

public static class TelemetryIngestRegistration
{
    /// <summary>OTLP JSON parser, secret redactor and COPY writer for the ingest endpoints (PL-07).</summary>
    public static IServiceCollection AddSentinelTelemetryIngest(this IServiceCollection services, IConfiguration configuration)
    {
        services.EnsurePersistence(configuration);
        services.TryAddSingleton<ISecretRedactor, SecretRedactor>();
        services.TryAddSingleton<OtlpJsonParser>();
        services.TryAddSingleton<ITelemetryWriter, TelemetryWriter>();
        return services;
    }
}
