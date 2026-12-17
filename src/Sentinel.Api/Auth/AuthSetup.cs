using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Sentinel.Api.Hubs;
using Sentinel.Api.Ingest;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Settings;

namespace Sentinel.Api.Auth;

/// <summary>JWT and pipeline token settings. Secrets come from environment variables only.</summary>
public sealed class AuthOptions
{
    public const string Issuer = "sentinel";
    public const string Audience = "sentinel-web";

    /// <summary>HS256 needs a key as long as its hash.</summary>
    public const int MinJwtKeyBytes = 32;

    /// <summary>Shortest token a pipeline or the Collector may sign in with.</summary>
    public const int MinSharedTokenLength = 16;

    /// <summary>How far the clocks of two machines may be apart.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>HS256 key (env SENTINEL_JWT_KEY), at least 32 bytes.</summary>
    public string JwtKey { get; set; } = string.Empty;

    /// <summary>Token for cd.yml / rollback.yml (env SENTINEL_PIPELINE_TOKEN). Empty disables the scheme.</summary>
    public string PipelineToken { get; set; } = string.Empty;

    /// <summary>8 h: a demo convenience so nobody is logged out mid-demo (documented in auth.md).</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Sentinel:Auth:RegistrationEnabled. Off = only seeded users and people an operator adds.</summary>
    public bool RegistrationEnabled { get; set; } = true;

    /// <summary>Sentinel:Auth:RegistrationEmailDomains, e.g. ["acme.test"]. Empty = any domain.</summary>
    public string[] RegistrationEmailDomains { get; set; } = [];

    public bool AllowsEmail(string email) => RegistrationEmailDomains.Length == 0
        || RegistrationEmailDomains.Contains(email.Trim().Split('@')[^1], StringComparer.OrdinalIgnoreCase);

    public SymmetricSecurityKey SigningKey() => new(Encoding.UTF8.GetBytes(JwtKey));
}

public static class Roles
{
    public const string Approver = nameof(UserRole.Approver);
    public const string Viewer = nameof(UserRole.Viewer);
    public const string Pipeline = "Pipeline";
}

public static class Policies
{
    public const string Approver = "Approver";
}

public static class TokenClaims
{
    /// <summary>User.TokenVersion when the token was issued; a token with an older one is refused.</summary>
    public const string Version = "ver";

    /// <summary>The token only reaches /auth until the temporary password is replaced.</summary>
    public const string MustChangePassword = "pwd_change";
}

/// <summary>Issues HS256 JWTs with sub, name, email, role and version claims.</summary>
public sealed class JwtTokenIssuer(IOptions<AuthOptions> options, IClock clock)
{
    private static readonly JsonWebTokenHandler Handler = new();

    public (string Token, DateTimeOffset ExpiresAt) Issue(User user)
    {
        var now = clock.UtcNow;
        var expires = now + options.Value.Lifetime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = AuthOptions.Issuer,
            Audience = AuthOptions.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(options.Value.SigningKey(), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [JwtRegisteredClaimNames.Name] = user.Name,
                [JwtRegisteredClaimNames.Email] = user.Email,
                ["role"] = user.Role.ToString(),
                [TokenClaims.Version] = user.TokenVersion,
                [TokenClaims.MustChangePassword] = user.MustChangePassword,
            },
        };
        return (Handler.CreateToken(descriptor), expires);
    }
}

/// <summary>"PipelineToken" scheme: bearer equal to SENTINEL_PIPELINE_TOKEN, role Pipeline. Only PL-16 routes opt in.</summary>
public sealed class PipelineTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IOptionsMonitor<AuthOptions> auth)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "PipelineToken";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var expected = auth.CurrentValue.PipelineToken;
        var header = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(expected) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var presented = Encoding.UTF8.GetBytes(header["Bearer ".Length..].Trim());
        if (!CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(expected)))
        {
            return Task.FromResult(AuthenticateResult.NoResult()); // may still be a JWT; the JWT scheme decides
        }

        var identity = new ClaimsIdentity([new Claim("name", "github-actions"), new Claim("role", Roles.Pipeline)], SchemeName, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

/// <summary>
/// Every POST/PUT/PATCH/DELETE action requires the Approver policy unless it is [AllowAnonymous] or declares its own
/// token schemes (ingest, pipeline). Applied by convention so a route added later cannot forget it (PL-T17).
/// </summary>
public sealed class ApproverWritesConvention : IActionModelConvention
{
    private static readonly HashSet<string> WriteMethods = ["POST", "PUT", "PATCH", "DELETE"];

    public void Apply(ActionModel action)
    {
        var attributes = action.Attributes.Concat(action.Controller.Attributes).ToList();
        if (attributes.OfType<IAllowAnonymous>().Any() ||
            attributes.OfType<IAuthorizeData>().Any(a => !string.IsNullOrEmpty(a.AuthenticationSchemes)))
        {
            return;
        }

        var methods = action.Selectors.SelectMany(s => s.EndpointMetadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()).SelectMany(m => m.HttpMethods)
            .Concat(action.Attributes.OfType<Microsoft.AspNetCore.Mvc.Routing.IActionHttpMethodProvider>().SelectMany(m => m.HttpMethods));
        if (!methods.Any(WriteMethods.Contains))
        {
            return;
        }

        foreach (var selector in action.Selectors)
        {
            selector.EndpointMetadata.Add(new AuthorizeAttribute(Policies.Approver));
        }
    }
}

/// <summary>401 and 403 as problem+json for every scheme.</summary>
public sealed class ProblemAuthorizationResultHandler(IProblemDetailsService problems) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Challenged)
        {
            foreach (var scheme in policy.AuthenticationSchemes.DefaultIfEmpty(JwtBearerDefaults.AuthenticationScheme))
            {
                await context.ChallengeAsync(scheme);
            }

            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context,
                    ProblemDetails = { Status = 401, Title = "Unauthorized", Detail = "A valid bearer token is required." },
                });
            }

            return;
        }

        if (authorizeResult.Forbidden)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await problems.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = { Status = 403, Title = "Forbidden", Detail = "Your role does not allow this action." },
            });
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}

public static class AuthSetup
{
    /// <summary>
    /// Every request, reads included, checks the user's row: a token stops working as soon as the account is turned off,
    /// its role or password changes, or it is reset. One primary-key lookup per request.
    /// </summary>
    internal static async Task EnsureUserStillValidAsync(TokenValidatedContext ctx)
    {
        if (!Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var userId))
        {
            ctx.Fail("The token has no user id.");
            return;
        }

        var contexts = ctx.HttpContext.RequestServices.GetRequiredService<IDbContextFactory<SentinelDbContext>>();
        // Not RequestAborted: the handler logs a cancelled read as an error each time a browser leaves a page early.
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Role, u.TokenVersion, u.DisabledAt }).FirstOrDefaultAsync(CancellationToken.None);
        if (user is null || user.DisabledAt is not null
            || !string.Equals(user.Role.ToString(), ctx.Principal!.FindFirst("role")?.Value, StringComparison.Ordinal)
            || !string.Equals(user.TokenVersion.ToString(CultureInfo.InvariantCulture), ctx.Principal!.FindFirst(TokenClaims.Version)?.Value, StringComparison.Ordinal))
        {
            ctx.Fail("The user no longer exists, or their role, password or access changed.");
        }
    }

    /// <summary>A temporary password opens /auth only (who am I, change it); everything else is 403 until it is replaced.</summary>
    public static IApplicationBuilder UseTemporaryPasswordGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (string.Equals(context.User.FindFirst(TokenClaims.MustChangePassword)?.Value, "true", StringComparison.OrdinalIgnoreCase)
            && !context.Request.Path.StartsWithSegments("/api/v1/auth"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = { Status = 403, Title = "Forbidden", Detail = "Replace your temporary password first." },
            });
            return;
        }

        await next(context);
    });

    public static IServiceCollection AddSentinelAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthOptions>()
            .Configure(o =>
            {
                var section = configuration.GetSection("Sentinel:Auth");
                o.RegistrationEnabled = section.GetValue(nameof(AuthOptions.RegistrationEnabled), o.RegistrationEnabled);
                o.RegistrationEmailDomains = SettingsCatalog.ReadList(configuration, "Sentinel:Auth:RegistrationEmailDomains");
                o.JwtKey = configuration["SENTINEL_JWT_KEY"] ?? configuration["Sentinel:Auth:JwtKey"] ?? string.Empty;
                o.PipelineToken = configuration["SENTINEL_PIPELINE_TOKEN"] ?? configuration["Sentinel:Auth:PipelineToken"] ?? string.Empty;
            })
            .Validate(o => Encoding.UTF8.GetByteCount(o.JwtKey) >= AuthOptions.MinJwtKeyBytes, $"SENTINEL_JWT_KEY must be at least {AuthOptions.MinJwtKeyBytes} bytes.")
            .Validate(o => o.PipelineToken.Length is 0 or >= AuthOptions.MinSharedTokenLength, $"SENTINEL_PIPELINE_TOKEN must be at least {AuthOptions.MinSharedTokenLength} characters.")
            .ValidateOnStart();
        services.AddSingleton<JwtTokenIssuer>();
        services.AddSingleton<UserConnections>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemAuthorizationResultHandler>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer()
            .AddScheme<AuthenticationSchemeOptions, CollectorTokenHandler>(CollectorTokenHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, PipelineTokenHandler>(PipelineTokenHandler.SchemeName, null);
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AuthOptions>>((jwt, auth) =>
            {
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = AuthOptions.Issuer,
                    ValidAudience = AuthOptions.Audience,
                    IssuerSigningKey = auth.Value.SigningKey(),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = AuthOptions.ClockSkew,
                    NameClaimType = "name",
                    RoleClaimType = "role",
                };
                jwt.Events = new JwtBearerEvents
                {
                    // Browsers cannot set headers on WebSockets: SignalR sends the token as access_token.
                    OnMessageReceived = ctx =>
                    {
                        var token = ctx.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        {
                            ctx.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                    OnTokenValidated = EnsureUserStillValidAsync,
                };
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Approver, p => p.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme).RequireRole(Roles.Approver));
        return services;
    }
}
