namespace Sentinel.Infrastructure.Realtime;

/// <summary>Sentinel:Events.</summary>
public sealed class EventOptions
{
    public const string SectionName = "Sentinel:Events";

    /// <summary>Validate every envelope against contracts/events.schema.json before storing it. Development and tests only.</summary>
    public bool ValidateSchema { get; set; }

    /// <summary>Schema file; empty means search upwards from the app directory for contracts/events.schema.json.</summary>
    public string SchemaPath { get; set; } = string.Empty;
}
