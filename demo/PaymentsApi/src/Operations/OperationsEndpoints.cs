using System.Security.Cryptography;
using System.Text;
using PaymentsApi.Data;
using PaymentsApi.Demo;

namespace PaymentsApi.Operations;

public sealed record HealthReport(string Status, string Database, string Version);

public sealed record VersionInfo(string Version, string? Commit);

public sealed record LeakSettings(bool Enabled, double Rate);

/// <summary>
/// /health and /version for the deploy stacks and Sentinel's verifier, and /admin/leak, the live bug toggle
/// used by the demo tools. None of them count towards the HTTP metrics: a 2 s health probe would otherwise
/// dilute the error rate Sentinel's detection rules read.
/// </summary>
public static class OperationsEndpoints
{
    public const string AdminTokenKey = "PAYMENTS_ADMIN_TOKEN";
    public const string AdminTokenHeader = "X-Admin-Token";

    public static void MapOperationsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", async (HealthDatabase database, AppVersion version, CancellationToken ct) =>
            {
                var up = await database.IsReachableAsync(ct);
                var report = new HealthReport(up ? "Healthy" : "Unhealthy", up ? "Up" : "Down", version.Version);
                return TypedResults.Json(report, statusCode: up ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
            })
            .DisableHttpMetrics();

        app.MapGet("/version", (AppVersion version) => TypedResults.Ok(new VersionInfo(version.Version, version.Commit)))
            .DisableHttpMetrics();

        var admin = app.MapGroup("/admin").AddEndpointFilter(RequireAdminToken).DisableHttpMetrics();
        admin.MapGet("/leak", (LeakSwitch leak) => TypedResults.Ok(new LeakSettings(leak.Enabled, leak.Rate)));
        admin.MapPut("/leak", (LeakSettings settings, LeakSwitch leak) =>
        {
            if (double.IsNaN(settings.Rate) || settings.Rate is < 0 or > 1)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["rate"] = ["Rate must be between 0 and 1."],
                });
            }

            leak.Set(settings.Enabled, settings.Rate);
            return Results.Ok(new LeakSettings(leak.Enabled, leak.Rate));
        });
    }

    // The toggle is off unless PAYMENTS_ADMIN_TOKEN is set; then the header must match it.
    private static async ValueTask<object?> RequireAdminToken(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var expected = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()[AdminTokenKey];
        if (string.IsNullOrEmpty(expected))
        {
            return Results.NotFound();
        }

        var supplied = context.HttpContext.Request.Headers[AdminTokenHeader].ToString();
        var match = CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return match ? await next(context) : Results.Unauthorized();
    }
}
