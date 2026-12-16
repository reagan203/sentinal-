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
using Sentinel.Api.Ingest;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Api.Auth;

/// <summary>JWT and pipeline token settings. Secrets come from environment variables only.</summary>
public sealed class AuthOptions
{
    public const string Issuer = "sentinel";
    public const string Audience = "sentinel-web";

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

/// <summary>Issues HS256 JWTs with sub, name, email and role claims.</summary>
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
    internal static async Task EnsureUserStillValidAsync(TokenValidatedContext ctx)
    {
        if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method) || HttpMethods.IsOptions(ctx.Request.Method))
        {
            return;
        }

        if (!Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var userId))
        {
            ctx.Fail("The token has no user id.");
            return;
        }

        var contexts = ctx.HttpContext.RequestServices.GetRequiredService<IDbContextFactory<SentinelDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(ctx.HttpContext.RequestAborted);
        var role = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (UserRole?)u.Role).FirstOrDefaultAsync(ctx.HttpContext.RequestAborted);
        if (role is null || !string.Equals(role.ToString(), ctx.Principal!.FindFirst("role")?.Value, StringComparison.Ordinal))
        {
            ctx.Fail("The user no longer exists or their role changed.");
        }
    }

    public static IServiceCollection AddSentinelAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthOptions>()
            .Configure(o =>
            {
                var section = configuration.GetSection("Sentinel:Auth");
                o.RegistrationEnabled = section.GetValue(nameof(AuthOptions.RegistrationEnabled), o.RegistrationEnabled);
                o.RegistrationEmailDomains = section.GetSection(nameof(AuthOptions.RegistrationEmailDomains)).Get<string[]>() ?? [];
                o.JwtKey = configuration["SENTINEL_JWT_KEY"] ?? configuration["Sentinel:Auth:JwtKey"] ?? string.Empty;
                o.PipelineToken = configuration["SENTINEL_PIPELINE_TOKEN"] ?? configuration["Sentinel:Auth:PipelineToken"] ?? string.Empty;
            })
            .Validate(o => Encoding.UTF8.GetByteCount(o.JwtKey) >= 32, "SENTINEL_JWT_KEY must be at least 32 bytes.")
            .Validate(o => o.PipelineToken.Length is 0 or >= 16, "SENTINEL_PIPELINE_TOKEN must be at least 16 characters.")
            .ValidateOnStart();
        services.AddSingleton<JwtTokenIssuer>();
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
                    ClockSkew = TimeSpan.FromSeconds(30),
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
