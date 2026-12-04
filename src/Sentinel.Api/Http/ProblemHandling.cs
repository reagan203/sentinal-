using System.Diagnostics;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Domain;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Api.Http;

/// <summary>Maps domain exceptions to problem+json. Anything else becomes a 500 without a stack trace outside Development.</summary>
public sealed class DomainExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Not Found"),
            InvalidStateException => (StatusCodes.Status409Conflict, "Invalid state"),
            ConflictException or ConcurrencyException or InvalidTransitionException => (StatusCodes.Status409Conflict, "Conflict"),
            UnknownEvidenceException => (StatusCodes.Status400BadRequest, "Bad Request"),
            // PL-19: Kestrel's body limit (413) and other malformed-request errors keep their own status code.
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (StatusCodes.Status413PayloadTooLarge, "Payload Too Large"),
            BadHttpRequestException bad => (bad.StatusCode, "Bad Request"),
            _ => (0, string.Empty),
        };
        if (status == 0)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        var details = new ProblemDetails { Status = status, Title = title, Detail = exception.Message };
        if (exception is InvalidStateException invalid)
        {
            // PL-18: the UI shows why an action is not possible right now.
            details.Type = ProblemTypes.InvalidState;
            details.Extensions["currentState"] = invalid.CurrentState;
        }

        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = details,
        });
    }
}

public static class ProblemHandling
{
    /// <summary>problem+json everywhere, with the W3C trace id so a UI error can be matched to server logs.</summary>
    public static IServiceCollection AddSentinelProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? ctx.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<DomainExceptionHandler>();
        return services;
    }

    /// <summary>Runs a FluentValidation validator; returns a 400 ValidationProblem result, or null when valid.</summary>
    public static async Task<IActionResult?> ValidateAsync<T>(this ControllerBase controller, IValidator<T> validator, T value, CancellationToken ct)
    {
        ValidationResult result = await validator.ValidateAsync(value, ct);
        if (result.IsValid)
        {
            return null;
        }

        foreach (var error in result.Errors)
        {
            controller.ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        }

        return controller.ValidationProblem(controller.ModelState);
    }
}

/// <summary>Documents a problem+json response for CT-14 (one attribute per status code).</summary>
public sealed class ProblemResponseAttribute(int statusCode)
    : ProducesResponseTypeAttribute(typeof(ProblemDetails), statusCode, "application/problem+json");
