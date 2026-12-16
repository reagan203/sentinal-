using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Sentinel.Api.Auth;
using Sentinel.Api.Http;
using Sentinel.Api.Hubs;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Auth;
using Sentinel.Infrastructure.Persistence.Queries;

namespace Sentinel.Api.Controllers;

public sealed record LoginRequest(string Email, string Password);

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(FieldLimits.Email);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(PasswordRules.MaxInputLength);
    }
}

public sealed record RegisterRequest(string Name, string Email, string Password);

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PasswordRules.MaxDisplayNameLength);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(FieldLimits.Email);
        RuleFor(x => x.Password).NewPassword();
    }
}

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(PasswordRules.MaxInputLength);
        RuleFor(x => x.NewPassword).NewPassword()
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must differ from the current one.");
    }
}

public static class PasswordRules
{
    public const int MinLength = 8;
    public const int MaxLength = 200;

    /// <summary>Longest password a sign-in will hash: more than any real one, less than an attack.</summary>
    public const int MaxInputLength = 500;

    /// <summary>Shorter than the column, so a name fits the dashboard.</summary>
    public const int MaxDisplayNameLength = 100;

    public static IRuleBuilderOptions<T, string> NewPassword<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MinimumLength(MinLength).MaximumLength(MaxLength);
}

/// <summary>At least one of the two; the one that is left out keeps its value.</summary>
public sealed record UpdateUserRequest(UserRole? Role, bool? Disabled);

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(x => x.Role).IsInEnum();
        RuleFor(x => x.Role).NotNull().When(x => x.Disabled is null).WithMessage("Give a role, or disabled.");
    }
}

public sealed record CreateUserRequest(string Name, string Email, UserRole? Role);

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PasswordRules.MaxDisplayNameLength);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(FieldLimits.Email);
        RuleFor(x => x.Role).NotNull().IsInEnum();
    }
}

public sealed record UserDto(Guid Id, string Name, string Email, string Role, bool Disabled, bool MustChangePassword)
{
    public static UserDto From(User user) =>
        new(user.Id, user.Name, user.Email, user.Role.ToString(), user.DisabledAt is not null, user.MustChangePassword);
}

/// <summary>The only time the temporary password is readable; Sentinel keeps its hash.</summary>
public sealed record TemporaryPasswordResponse(UserDto User, string TemporaryPassword);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

/// <summary>FR-25: sign-in, sign-up (PL-22), the current user and their password.</summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(UserAccounts users, JwtTokenIssuer tokens, UserConnections connections) : ControllerBase
{
    public const string LoginRateLimit = "login";
    public const string RegisterRateLimit = "register";

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(LoginRateLimit)]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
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

        if (user.DisabledAt is not null)
        {
            // The password was right, so this tells the owner of the account and nobody else.
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", detail: "This account is turned off. Ask an Approver.");
        }

        var (token, expiresAt) = tokens.Issue(user);
        return Ok(new LoginResponse(token, expiresAt, UserDto.From(user)));
    }

    /// <summary>
    /// Self-service sign-up: always a Viewer, signed in at once. An Approver raises the role (PATCH /users/{id}).
    /// Sentinel:Auth:RegistrationEnabled = false turns it off; RegistrationEmailDomains limits who may join.
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RegisterRateLimit)]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(403)]
    [ProblemResponse(409)]
    [ProblemResponse(429)]
    public async Task<IActionResult> Register(RegisterRequest request, [FromServices] IValidator<RegisterRequest> validator,
        [FromServices] IOptions<AuthOptions> options, CancellationToken ct)
    {
        if (!options.Value.RegistrationEnabled)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", detail: "Sign-up is turned off on this server. Ask an Approver for an account.");
        }

        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        if (!options.Value.AllowsEmail(request.Email))
        {
            ModelState.AddModelError(nameof(request.Email), "This e-mail domain cannot sign up here.");
            return ValidationProblem(ModelState);
        }

        var user = await users.RegisterAsync(request.Name, request.Email, request.Password, ct);
        if (user is null)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "An account with this e-mail already exists.");
        }

        var (token, expiresAt) = tokens.Issue(user);
        return Created("/api/v1/auth/me", new LoginResponse(token, expiresAt, UserDto.From(user)));
    }

    /// <summary>
    /// Any signed-in user changes their own password. It ends every session of the user, so the answer is a new one for
    /// this browser. A wrong current password is a 400 field error, not a 401: the session is still valid. Naming the
    /// scheme opts out of ApproverWritesConvention.
    /// </summary>
    [HttpPost("password")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [EnableRateLimiting(LoginRateLimit)]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(429)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, [FromServices] IValidator<ChangePasswordRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var user = await users.ChangePasswordAsync(CurrentUser.Id(User), request.CurrentPassword, request.NewPassword, ct);
        if (user is null)
        {
            ModelState.AddModelError(nameof(request.CurrentPassword), "The current password is wrong.");
            return ValidationProblem(ModelState);
        }

        connections.Abort(user.Id);
        var (token, expiresAt) = tokens.Issue(user);
        return Ok(new LoginResponse(token, expiresAt, UserDto.From(user)));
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

        return Ok(UserDto.From(user));
    }
}

/// <summary>Who has access and with which role (PL-22). Approver only, reads included: the list holds e-mail addresses.</summary>
[ApiController]
[Route("api/v1/users")]
[Authorize(Policy = Policies.Approver)]
public sealed class UsersController(UserAccounts users, UserConnections connections) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<Paged<UserDto>>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    public async Task<IActionResult> List([FromQuery] PageQuery query, [FromServices] IValidator<PageQuery> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, query, ct) is { } invalid)
        {
            return invalid;
        }

        var found = await users.ListAsync(query.Page, query.PageSize, ct);
        return Ok(new Paged<UserDto>(found.Items.Select(UserDto.From).ToList(), found.Page, found.PageSize, found.Total));
    }

    /// <summary>Adds an account with a one-time password to hand over; the only way in when sign-up is turned off.</summary>
    [HttpPost]
    [ProducesResponseType<TemporaryPasswordResponse>(StatusCodes.Status201Created)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Create(CreateUserRequest request, [FromServices] IValidator<CreateUserRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        if (await users.CreateAsync(request.Name, request.Email, request.Role!.Value, ct) is not { } created)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: "An account with this e-mail already exists.");
        }

        Response.Headers.CacheControl = "no-store";
        return Created($"/api/v1/users/{created.User.Id}", new TemporaryPasswordResponse(UserDto.From(created.User), created.TemporaryPassword));
    }

    /// <summary>For a forgotten password: a new one-time password, shown once. Ends the user's sessions. 409 for your own.</summary>
    [HttpPost("{id:guid}/reset-password")]
    [ProducesResponseType<TemporaryPasswordResponse>(StatusCodes.Status200OK)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<TemporaryPasswordResponse> ResetPassword(Guid id, CancellationToken ct)
    {
        var (user, password) = await users.ResetPasswordAsync(CurrentUser.Id(User), id, ct);
        connections.Abort(id);
        Response.Headers.CacheControl = "no-store";
        return new TemporaryPasswordResponse(UserDto.From(user), password);
    }

    /// <summary>Changes a user's role or turns the account off or on. 409 for your own: there is always at least one Approver left.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(403)]
    [ProblemResponse(404)]
    [ProblemResponse(409)]
    public async Task<IActionResult> Update(Guid id, UpdateUserRequest request, [FromServices] IValidator<UpdateUserRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var user = await users.UpdateAsync(CurrentUser.Id(User), id, request.Role, request.Disabled, ct);
        connections.Abort(id);
        return Ok(UserDto.From(user));
    }
}
