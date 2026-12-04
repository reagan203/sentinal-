using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Sentinel.Api.Ingest;

/// <summary>Sentinel:Ingest. The Collector authenticates with this bearer token (env Sentinel__Ingest__CollectorToken).</summary>
public sealed class IngestOptions
{
    public const string SectionName = "Sentinel:Ingest";

    /// <summary>Shared secret; empty means ingest is closed (every request gets 401).</summary>
    public string CollectorToken { get; set; } = string.Empty;
}

/// <summary>"CollectorToken" scheme: bearer token compared in constant time with <see cref="IngestOptions.CollectorToken"/>.</summary>
public sealed class CollectorTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<IngestOptions> ingest)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "CollectorToken";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var expected = ingest.CurrentValue.CollectorToken;
        if (string.IsNullOrEmpty(expected))
        {
            return Task.FromResult(AuthenticateResult.Fail("Ingest is closed: Sentinel:Ingest:CollectorToken is not set."));
        }

        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var presented = Encoding.UTF8.GetBytes(header["Bearer ".Length..].Trim());
        if (!CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(expected)))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid collector token."));
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "otel-collector")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Results.Problem(statusCode: 401, title: "Unauthorized", detail: "A valid collector bearer token is required.")
            .ExecuteAsync(Context);
    }
}
