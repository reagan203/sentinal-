using Sentinel.Domain;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.Infrastructure.Telemetry.Otlp;

/// <summary>Result of parsing one OTLP export request: accepted rows and the number of records rejected.</summary>
public sealed record OtlpParseResult<T>(IReadOnlyList<T> Accepted, int Rejected, string? FirstError);

/// <summary>
/// OTLP/HTTP JSON (not protobuf) parser for logs and traces (PL-07). Ids are hex strings, nanosecond timestamps are
/// strings or numbers, values are AnyValue. Every text value goes through the redactor before it is returned.
/// </summary>
public sealed class OtlpJsonParser(ISecretRedactor redactor)
{
    private const string Unknown = "unknown";

    public OtlpParseResult<TelemetryLog> ParseLogs(JsonElement root)
    {
        var logs = new List<TelemetryLog>();
        var rejected = 0;
        string? firstError = null;
        foreach (var resourceLogs in Array(root, "resourceLogs"))
        {
            var resource = ResourceAttributes(resourceLogs);
            var (service, environment) = Identity(resource);
            foreach (var scopeLogs in Array(resourceLogs, "scopeLogs"))
            {
                foreach (var record in Array(scopeLogs, "logRecords"))
                {
                    try
                    {
                        var attributes = Attributes(record);
                        AddResource(attributes, resource);
                        var time = Nanos(record, "timeUnixNano") ?? Nanos(record, "observedTimeUnixNano")
                            ?? throw new FormatException("log record has no timeUnixNano");
                        logs.Add(new TelemetryLog
                        {
                            ServiceName = service,
                            Environment = environment,
                            Timestamp = time,
                            Severity = Severity(record),
                            Body = redactor.Redact(record.TryGetProperty("body", out var body) ? AnyValueText(body) : string.Empty),
                            TraceId = HexId(record, "traceId", 32),
                            SpanId = HexId(record, "spanId", 16),
                            Attributes = attributes.ToJsonString(),
                        });
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
                    {
                        rejected++;
                        firstError ??= ex.Message;
                    }
                }
            }
        }

        return new(logs, rejected, firstError);
    }

    public OtlpParseResult<TelemetrySpan> ParseSpans(JsonElement root)
    {
        var spans = new List<TelemetrySpan>();
        var rejected = 0;
        string? firstError = null;
        foreach (var resourceSpans in Array(root, "resourceSpans"))
        {
            var resource = ResourceAttributes(resourceSpans);
            var (service, _) = Identity(resource);
            foreach (var scopeSpans in Array(resourceSpans, "scopeSpans"))
            {
                foreach (var span in Array(scopeSpans, "spans"))
                {
                    try
                    {
                        var start = Nanos(span, "startTimeUnixNano") ?? throw new FormatException("span has no startTimeUnixNano");
                        var end = Nanos(span, "endTimeUnixNano") ?? start;
                        var attributes = Attributes(span);
                        AddResource(attributes, resource);
                        spans.Add(new TelemetrySpan
                        {
                            TraceId = HexId(span, "traceId", 32) ?? throw new FormatException("span has no traceId"),
                            SpanId = HexId(span, "spanId", 16) ?? throw new FormatException("span has no spanId"),
                            ParentSpanId = HexId(span, "parentSpanId", 16),
                            ServiceName = service,
                            Name = redactor.Redact(Str(span, "name") ?? string.Empty).Truncate(FieldLimits.SpanName),
                            StartTime = start,
                            DurationMs = Math.Max(0, (end - start).TotalMilliseconds),
                            Status = SpanStatus(span),
                            Attributes = attributes.ToJsonString(),
                        });
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
                    {
                        rejected++;
                        firstError ??= ex.Message;
                    }
                }
            }
        }

        return new(spans, rejected, firstError);
    }

    private static IEnumerable<JsonElement> Array(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray()
            : [];

    private JsonObject ResourceAttributes(JsonElement container) =>
        container.TryGetProperty("resource", out var resource) ? Attributes(resource) : [];

    private static (string Service, string Environment) Identity(JsonObject resource)
    {
        static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
        var service = Text(resource, "service.name") ?? Unknown;
        var environment = Text(resource, "deployment.environment") ?? Text(resource, "deployment.environment.name") ?? Unknown;
        return (service.Truncate(FieldLimits.ServiceName), environment.Truncate(FieldLimits.TelemetryEnvironment));
    }

    /// <summary>Resource attributes other than the ones stored in their own columns go under "resource".</summary>
    private static void AddResource(JsonObject attributes, JsonObject resource)
    {
        var extra = new JsonObject();
        foreach (var (key, value) in resource)
        {
            if (key is not ("service.name" or "deployment.environment" or "deployment.environment.name"))
            {
                extra[key] = value?.DeepClone();
            }
        }

        if (extra.Count > 0)
        {
            attributes["resource"] = extra;
        }
    }

    private JsonObject Attributes(JsonElement owner)
    {
        var result = new JsonObject();
        foreach (var kv in Array(owner, "attributes"))
        {
            var key = Str(kv, "key");
            if (key is null || !kv.TryGetProperty("value", out var value))
            {
                continue;
            }

            result[key] = AnyValue(value);
        }

        return result;
    }

    /// <summary>AnyValue to JSON: strings redacted, ints as numbers (OTLP JSON sends int64 as strings), arrays and kvlists recursively.</summary>
    private JsonNode? AnyValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (value.TryGetProperty("stringValue", out var s))
        {
            return JsonValue.Create(redactor.Redact(s.GetString() ?? string.Empty));
        }

        if (value.TryGetProperty("boolValue", out var b))
        {
            return JsonValue.Create(b.ValueKind == JsonValueKind.True);
        }

        if (value.TryGetProperty("intValue", out var i))
        {
            return JsonValue.Create(i.ValueKind == JsonValueKind.String ? long.Parse(i.GetString()!, CultureInfo.InvariantCulture) : i.GetInt64());
        }

        if (value.TryGetProperty("doubleValue", out var d))
        {
            return JsonValue.Create(d.ValueKind == JsonValueKind.String ? double.Parse(d.GetString()!, CultureInfo.InvariantCulture) : d.GetDouble());
        }

        if (value.TryGetProperty("bytesValue", out var bytes))
        {
            return JsonValue.Create(bytes.GetString());
        }

        if (value.TryGetProperty("arrayValue", out var array))
        {
            return new JsonArray(Array(array, "values").Select(AnyValue).ToArray());
        }

        if (value.TryGetProperty("kvlistValue", out var kvlist))
        {
            return Attributes(RenameValues(kvlist));
        }

        return null;
    }

    /// <summary>kvlistValue has "values" where attributes have "attributes"; re-shape so <see cref="Attributes"/> can read it.</summary>
    private static JsonElement RenameValues(JsonElement kvlist)
    {
        var values = kvlist.TryGetProperty("values", out var v) ? v.GetRawText() : "[]";
        using var doc = JsonDocument.Parse($$"""{"attributes":{{values}}}""");
        return doc.RootElement.Clone();
    }

    /// <summary>Log body as text: stringValue as is, anything else as compact JSON.</summary>
    private string AnyValueText(JsonElement body)
    {
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("stringValue", out var s))
        {
            return s.GetString() ?? string.Empty;
        }

        return AnyValue(body)?.ToJsonString() ?? string.Empty;
    }

    private static DateTimeOffset? Nanos(JsonElement owner, string name)
    {
        if (!owner.TryGetProperty(name, out var v))
        {
            return null;
        }

        var nanos = v.ValueKind == JsonValueKind.String ? ulong.Parse(v.GetString()!, CultureInfo.InvariantCulture) : v.GetUInt64();
        if (nanos == 0)
        {
            return null;
        }

        // Ticks are 100 ns; Postgres keeps microseconds.
        return DateTimeOffset.UnixEpoch.AddTicks((long)(nanos / 100));
    }

    private static string? HexId(JsonElement owner, string name, int length)
    {
        var raw = Str(owner, name);
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (raw.Length != length || !raw.All(Uri.IsHexDigit))
        {
            throw new FormatException($"{name} must be {length} hex characters (OTLP JSON encoding)");
        }

        var lower = raw.ToLowerInvariant();
        return lower.All(c => c == '0') ? null : lower;
    }

    private static string Severity(JsonElement record)
    {
        var text = Str(record, "severityText");
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text.Truncate(FieldLimits.LogSeverity);
        }

        var number = record.TryGetProperty("severityNumber", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0;
        return number switch
        {
            >= 1 and <= 4 => "Trace",
            >= 5 and <= 8 => "Debug",
            >= 9 and <= 12 => "Information",
            >= 13 and <= 16 => "Warning",
            >= 17 and <= 20 => "Error",
            >= 21 and <= 24 => "Critical",
            _ => "Unspecified",
        };
    }

    private static string SpanStatus(JsonElement span)
    {
        if (!span.TryGetProperty("status", out var status) || !status.TryGetProperty("code", out var code))
        {
            return "Unset";
        }

        var value = code.ValueKind == JsonValueKind.Number ? code.GetInt32().ToString(CultureInfo.InvariantCulture) : code.GetString();
        return value switch
        {
            "1" or "STATUS_CODE_OK" => "Ok",
            "2" or "STATUS_CODE_ERROR" => "Error",
            _ => "Unset",
        };
    }

    private static string? Str(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

}
