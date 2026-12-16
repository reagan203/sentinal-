using Sentinel.Domain;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Sentinel.Api.Http;
using Sentinel.Infrastructure.Pipeline;
using Sentinel.Infrastructure.Observability;

namespace Sentinel.Api.Webhooks;

/// <summary>Sentinel:GitHub:WebhookSecret, or env SENTINEL_GITHUB_WEBHOOK_SECRET. Empty rejects every delivery.</summary>
public sealed class GitHubWebhookOptions
{
    public string Secret { get; set; } = string.Empty;
}

/// <summary>
/// POST /api/v1/webhooks/github (PL-15, FR-15, deep-end O6). Verifies X-Hub-Signature-256 on the raw bytes, stores
/// the delivery and its processing job in one transaction, and answers 202 at once. No GitHub calls and no
/// orchestrator work happen inside the request: GitHub gives up after 10 s.
/// </summary>
[ApiController]
[Route("api/v1/webhooks/github")]
[AllowAnonymous] // Authenticated by the HMAC signature instead.
[EnableRateLimiting(RateLimit)]
[RequestSizeLimit(MaxBodyBytes)]
public sealed partial class GitHubWebhookController(
    WebhookIntake intake,
    IOptions<GitHubWebhookOptions> options,
    WebhookFailureLimiter failures,
    ILogger<GitHubWebhookController> logger) : ControllerBase
{
    public const string RateLimit = "webhooks";
    public const int MaxBodyBytes = 2 * 1024 * 1024;
    private const int ReadChunkBytes = 16 * 1024;

    public sealed record WebhookAccepted(string Id, string Status);

    [HttpPost]
    [ProducesResponseType<WebhookAccepted>(StatusCodes.Status202Accepted)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(429)]
    public async Task<IActionResult> Receive(
        [FromHeader(Name = "X-Hub-Signature-256")] string? signature,
        [FromHeader(Name = "X-GitHub-Event")] string? gitHubEvent,
        [FromHeader(Name = "X-GitHub-Delivery")] string? deliveryId,
        CancellationToken ct)
    {
        // a) Raw bytes first: the signature covers exactly what GitHub sent, before any JSON parsing.
        var body = await ReadBodyAsync(ct);
        if (body is null)
        {
            return Problem(statusCode: 400, title: "Body too large", detail: $"Webhook bodies are limited to {MaxBodyBytes / 1024 / 1024} MB.");
        }

        if (!GitHubWebhookSignature.IsValid(options.Value.Secret, body, signature))
        {
            LogRejected(logger, deliveryId ?? "(none)", string.IsNullOrEmpty(options.Value.Secret) ? "no webhook secret configured" : "bad or missing signature");
            PlatformMetrics.WebhookDelivery("bad_signature");
            // PL-19: only failed signatures count against the strict 30/min limit; signed bursts use the 600/min policy.
            if (failures.RecordFailure(Hardening.ClientKey(HttpContext)) is { } retryAfter)
            {
                await Hardening.WriteTooManyRequestsAsync(HttpContext, retryAfter);
                return new EmptyResult();
            }

            return Problem(statusCode: 401, title: "Unauthorized", detail: "Missing or invalid X-Hub-Signature-256.");
        }

        if (string.IsNullOrWhiteSpace(deliveryId) || deliveryId.Length > FieldLimits.DeliveryId || string.IsNullOrWhiteSpace(gitHubEvent) || gitHubEvent.Length > FieldLimits.DeliveryEvent)
        {
            return Problem(statusCode: 400, title: "Invalid delivery", detail: $"X-GitHub-Delivery (max {FieldLimits.DeliveryId}) and X-GitHub-Event (max {FieldLimits.DeliveryEvent}) are required.");
        }

        string json;
        try
        {
            json = Encoding.UTF8.GetString(body);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("not an object");
            }
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return Problem(statusCode: 400, title: "Invalid JSON", detail: "The webhook body must be a JSON object.");
        }

        // b) + c) Store and enqueue atomically; a known delivery id is a duplicate and does nothing.
        var stored = await intake.AcceptAsync(deliveryId, gitHubEvent, json, ct);
        PlatformMetrics.WebhookDelivery(stored ? "accepted" : "duplicate");
        LogAccepted(logger, deliveryId, gitHubEvent, stored ? "queued" : "duplicate");
        return StatusCode(StatusCodes.Status202Accepted, new WebhookAccepted(deliveryId, stored ? "queued" : "duplicate"));
    }

    private async Task<byte[]?> ReadBodyAsync(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[ReadChunkBytes];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub webhook {DeliveryId} rejected: {Reason}")]
    private static partial void LogRejected(ILogger logger, string deliveryId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub webhook {DeliveryId} ({Event}) {Result}")]
    private static partial void LogAccepted(ILogger logger, string deliveryId, string @event, string result);
}
