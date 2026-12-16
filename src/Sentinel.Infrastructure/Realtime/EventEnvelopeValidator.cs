using System.Text.Json;
using Json.Schema;
using Sentinel.Contracts;

namespace Sentinel.Infrastructure.Realtime;

/// <summary>Validates envelopes against contracts/events.schema.json (CT-15 helper; Development and tests only).</summary>
public sealed class EventEnvelopeValidator
{
    /// <summary>Enough to find the mistake without flooding the log.</summary>
    private const int MaxReportedErrors = 5;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly JsonSchema _schema;

    public EventEnvelopeValidator(string schemaPath)
    {
        // Each validator gets its own registry so repeated construction (tests) never clashes on the schema $id.
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        _schema = JsonSchema.FromText(File.ReadAllText(schemaPath), options);
    }

    public static string FindSchema(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "contracts", "events.schema.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("contracts/events.schema.json not found above the application directory. Set Sentinel:Events:SchemaPath.");
    }

    /// <summary>Returns null when valid, else a short description of the first errors.</summary>
    public string? Validate(IncidentEventEnvelope envelope)
    {
        var element = JsonSerializer.SerializeToElement(envelope, Web);
        var result = _schema.Evaluate(element, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        if (result.IsValid)
        {
            return null;
        }

        var errors = (result.Details ?? [])
            .Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"))
            .Distinct()
            .Take(MaxReportedErrors);
        return string.Join("; ", errors);
    }
}
