using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Sentinel.Api.Auth;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Auth;

namespace Sentinel.Api.Controllers;

public sealed record LoginRequest(string Email, string Password);

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(500);
    }
}

public sealed record UserDto(Guid Id, string Name, string Email, string Role);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

/// <summary>FR-25: login for seeded users and the current user.</summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(UserAccounts users, JwtTokenIssuer tokens) : ControllerBase
{
    public const string LoginRateLimit = "login";

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(LoginRateLimit)]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(429)]
    public async Task<IActionResult> Login(LoginRequest request, [FromServices] IValidator<LoginRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var user = await users.VerifyAsync(request.Email, request.Password, ct);
        if (user is null)
        {
            // Generic on purpose: never reveal whether the email or the password was wrong.
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "Invalid email or password.");
        }

        var (token, expiresAt) = tokens.Issue(user);
        return Ok(new LoginResponse(token, expiresAt, new UserDto(user.Id, user.Name, user.Email, user.Role.ToString())));
    }

    [HttpGet("me")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var sub = User.FindFirstValue("sub");
        var user = Guid.TryParse(sub, out var id) ? await users.GetAsync(id, ct) : null;
        if (user is null)
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "The token's user no longer exists.");
        }

        return Ok(new UserDto(user.Id, user.Name, user.Email, user.Role.ToString()));
    }
}
