using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PaymentsApi;
using PaymentsApi.Data;
using PaymentsApi.Demo;
using PaymentsApi.Operations;
using PaymentsApi.Payments;
using PaymentsApi.Services;
using PaymentsApi.Telemetry;

if (args is [HealthProbe.Command, ..])
{
    return await HealthProbe.RunAsync(args.Length > 1 ? args[1] : HealthProbe.DefaultUrl);
}

var builder = WebApplication.CreateBuilder(args);
var version = AppVersion.Resolve(builder.Configuration);

builder.Services.AddSingleton(version);
builder.Services.AddProblemDetails();
builder.Services.AddPaymentsDatabase(builder.Configuration);
builder.Services.AddHostedService<SchemaInitializer>();
builder.Services.AddSingleton<PaymentsTelemetry>();
builder.Services.AddSingleton(LeakSwitch.FromConfiguration(builder.Configuration));

// PaymentProcessor and FeatureFlags are the golden-fixture code (fixtures/inc-1042/repo). The leak switch
// decides per payment whether the flag is on.
builder.Services.AddScoped(sp => sp.GetRequiredService<LeakSwitch>().NextFlags());
builder.Services.AddScoped<PaymentProcessor>();

// Telemetry (docs/srs telemetry guide 4.1). Service name and version tag every span, metric and log.
var otel = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource =>
    {
        resource.AddService("payments-api", serviceVersion: version.Version);
        // The deploy stacks set deployment.environment through OTEL_RESOURCE_ATTRIBUTES; local runs use the host's.
        if (builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"]?.Contains("deployment.environment", StringComparison.Ordinal) != true)
        {
            resource.AddAttributes([new("deployment.environment", builder.Environment.EnvironmentName.ToLowerInvariant())]);
        }
    })
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation(options => options.Filter = context => IsPaymentTraffic(context.Request.Path))
        .AddSource(PaymentsTelemetry.SourceName)
        .AddSource("Npgsql"))
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddRuntimeInstrumentation()
        .AddMeter(PaymentsTelemetry.SourceName)
        // Requests wait up to 15 s for a pooled connection. The default buckets stop at 10 s, which would cap
        // p95 at exactly 10 s during the incident (deep-end: histogram saturation).
        .AddView("http.server.request.duration", new ExplicitBucketHistogramConfiguration
        {
            Boundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10, 15, 20, 30, 60],
        }));

builder.Logging.AddOpenTelemetry(logging =>
{
    logging.IncludeScopes = true;
    logging.IncludeFormattedMessage = true;
});

// Export only when a collector is configured (the deploy stacks set OTEL_EXPORTER_OTLP_ENDPOINT).
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    otel.UseOtlpExporter();
}

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapPaymentEndpoints();
app.MapOperationsEndpoints();

app.Lifetime.ApplicationStarted.Register(() =>
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PaymentsApi")
        .LogInformation("Application started. Version {Version} ({Commit})", version.Version, version.Commit ?? "unknown commit"));

app.Run();
return 0;

// Health probes, version checks and the toggle are not payment traffic; keep them out of the traces Sentinel reads.
static bool IsPaymentTraffic(PathString path) =>
    !path.StartsWithSegments("/health") && !path.StartsWithSegments("/version") && !path.StartsWithSegments("/admin");

public partial class Program;
