using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sentinel.Application.Orchestration;

public sealed record RemediationProposal(
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("diff")] string Diff,
    [property: JsonPropertyName("explanation")] string Explanation,
    [property: JsonPropertyName("risks")] string Risks)
{
    public string ToJson() => JsonSerializer.Serialize(this);

    public static RemediationProposal? TryParse(string? remJson)
    {
        if (string.IsNullOrWhiteSpace(remJson)) return null;
        try
        {
            var remProposal = JsonSerializer.Deserialize<RemediationProposal>(remJson);
            return remProposal is { Diff.Length: > 0 } ? remProposal with
            {
                Summary = remProposal.Summary ?? string.Empty,
                Explanation = remProposal.Explanation ?? string.Empty,
                Risks = remProposal.Risks ?? string.Empty,
            } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public static class EvidenceSources
{
    public const string Sandbox = "sandbox";
    public const string Ci = "github-actions";
    public const string Review = "approval";

    /// <summary>A deployment or rollback run that failed. Not feedback: the patch is not to blame.</summary>
    public const string Delivery = "delivery";

    public static IReadOnlyList<string> Feedback { get; } = [Sandbox, Ci, Review];
}
