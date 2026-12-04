using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Api.Http;
using Sentinel.Api.Ingest;
using Sentinel.Infrastructure.Telemetry;
using Sentinel.Infrastructure.Telemetry.Otlp;

namespace Sentinel.Api.Controllers;

/// <summary>OTLP/HTTP JSON ingest for logs and traces, called by the Collector's otlphttp exporter (PL-07, FR-03).</summary>
[ApiController]
[Route("api/v1/ingest/otlp")]
[Authorize(AuthenticationSchemes = CollectorTokenHandler.SchemeName)]
[RequestSizeLimit(MaxBodyBytes)]
public sealed partial class IngestController(OtlpJsonParser parser, ITelemetryWriter writer, ILogger<IngestController> logger) : ControllerBase
{
    public const int MaxBodyBytes = 8 * 1024 * 1024;

    [HttpPost("logs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(413)]
    [ProblemResponse(415)]
    public async Task<IActionResult> Logs(CancellationToken ct)
    {
        using var doc = await ReadAsync(ct);
        if (doc is null)
        {
            return InvalidJson();
        }

        var result = parser.ParseLogs(doc.RootElement);
        await writer.WriteAsync(result.Accepted, [], ct);
        LogIngested(logger, "logs", result.Accepted.Count, result.Rejected);
        return Ok(Partial("rejectedLogRecords", result.Rejected, result.FirstError));
    }

    [HttpPost("traces")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProblemResponse(400)]
    [ProblemResponse(401)]
    [ProblemResponse(413)]
    [ProblemResponse(415)]
    public async Task<IActionResult> Traces(CancellationToken ct)
    {
        using var doc = await ReadAsync(ct);
        if (doc is null)
        {
            return InvalidJson();
        }

        var result = parser.ParseSpans(doc.RootElement);
        await writer.WriteAsync([], result.Accepted, ct);
        LogIngested(logger, "spans", result.Accepted.Count, result.Rejected);
        return Ok(Partial("rejectedSpans", result.Rejected, result.FirstError));
    }

    private async Task<JsonDocument?> ReadAsync(CancellationToken ct)
    {
        if (!IsJson())
        {
            return null;
        }

        try
        {
            return await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Checked here rather than with [Consumes]: a [Consumes] mismatch fails endpoint selection before this
    // controller's collector-token scheme applies, so the caller would see 401 instead of 415.
    private bool IsJson() =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(Request.ContentType, out var type) &&
        type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);

    private ObjectResult InvalidJson() => IsJson()
        ? Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid OTLP JSON", detail: "The body is not valid JSON.")
        : Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Unsupported Media Type", detail: "Only OTLP/HTTP JSON (application/json) is accepted.");

    /// <summary>OTLP ExportLogsServiceResponse / ExportTraceServiceResponse shape.</summary>
    private static Dictionary<string, object> Partial(string counter, int rejected, string? error)
    {
        var partial = new Dictionary<string, object>();
        if (rejected > 0)
        {
            partial[counter] = rejected;
            partial["errorMessage"] = error ?? "rejected";
        }

        return new() { ["partialSuccess"] = partial };
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "OTLP ingest {Signal}: {Accepted} accepted, {Rejected} rejected")]
    private static partial void LogIngested(ILogger logger, string signal, int accepted, int rejected);
}
