using System.Diagnostics;
using PaymentsApi.Services;
using PaymentsApi.Telemetry;

namespace PaymentsApi.Payments;

/// <summary>Body of POST /payments. The id is assigned by the server.</summary>
public sealed record CreatePayment(decimal? Amount, string? Currency);

public static partial class PaymentEndpoints
{
    public static readonly IReadOnlySet<string> Currencies = new HashSet<string>(StringComparer.Ordinal) { "EUR", "GBP", "KES", "USD" };

    public const decimal MaxAmount = 1_000_000m;

    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/payments", CreateAsync)
            .Produces<PaymentResult>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    /// <summary>Field errors for a payment request; empty when it is valid (UI-T05).</summary>
    public static Dictionary<string, string[]> Validate(CreatePayment? body)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (body?.Amount is not { } amount)
        {
            errors["amount"] = ["Amount is required."];
        }
        else if (amount <= 0)
        {
            errors["amount"] = ["Amount must be greater than 0."];
        }
        else if (amount > MaxAmount)
        {
            errors["amount"] = [$"Amount must not exceed {MaxAmount:0}."];
        }
        else if (decimal.Round(amount, 2) != amount)
        {
            errors["amount"] = ["Amount must have at most 2 decimal places."];
        }

        if (string.IsNullOrWhiteSpace(body?.Currency))
        {
            errors["currency"] = ["Currency is required."];
        }
        else if (!Currencies.Contains(body.Currency))
        {
            errors["currency"] = [$"Currency must be one of {string.Join(", ", Currencies.Order())}."];
        }

        return errors;
    }

    private static async Task<IResult> CreateAsync(
        CreatePayment? body,
        PaymentProcessor processor,
        PaymentsTelemetry telemetry,
        ILogger<PaymentProcessor> logger,
        CancellationToken ct)
    {
        var errors = Validate(body);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var request = new PaymentRequest(Guid.NewGuid(), body!.Amount!.Value, body.Currency!);
        var started = Stopwatch.GetTimestamp();
        using var wait = PoolWaitSpan.Start();
        try
        {
            var result = await processor.ProcessPaymentAsync(request, ct);
            telemetry.PaymentAccepted();
            LogProcessed(logger, result.Id, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return TypedResults.Created((string?)null, result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            wait.Fail(ex);
            telemetry.PaymentFailed();
            Activity.Current?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            // Same shape as the golden fixture: "Payment failed: Npgsql.NpgsqlException (0x80004005): The connection pool ..."
            LogFailed(logger, ex, $"{ex.GetType().FullName} (0x{ex.HResult:X8}): {ex.Message}");
            return TypedResults.Problem(
                title: "Payment could not be processed",
                detail: "The payment was not saved. Try again later.",
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment {PaymentId} processed in {ElapsedMs} ms")]
    private static partial void LogProcessed(ILogger logger, Guid paymentId, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payment failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string reason);
}
