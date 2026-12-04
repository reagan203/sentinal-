using System.Globalization;
using System.Text;

namespace Sentinel.Infrastructure.GitHub;

/// <summary>What a fix PR says (SRS A.3). Dev 2's orchestrator fills it from the investigation and validation.</summary>
/// <param name="IncidentKey">e.g. INC-1042.</param>
/// <param name="Summary">One line, e.g. "release DB connections in ProcessPaymentAsync".</param>
/// <param name="RootCause">Root cause sentence.</param>
/// <param name="Confidence">0..1.</param>
/// <param name="Evidence">Evidence lines with their ids, e.g. "pool at 100% (metric e1)".</param>
/// <param name="FilesChanged">Files in the diff.</param>
/// <param name="LinesChanged">Lines changed.</param>
/// <param name="RegressionTests">Regression tests added.</param>
/// <param name="Passed">Sandbox tests passed.</param>
/// <param name="Failed">Sandbox tests failed.</param>
/// <param name="Risk">Risk statement, e.g. "low; behaviour unchanged except connection lifetime".</param>
/// <param name="RemediationId">Remediation id: becomes the hidden marker cd.yml reads (PL-12).</param>
public sealed record PullRequestBodyModel(
    string IncidentKey,
    string Summary,
    string RootCause,
    decimal Confidence,
    IReadOnlyList<string> Evidence,
    int FilesChanged,
    int LinesChanged,
    int RegressionTests,
    int Passed,
    int Failed,
    string Risk,
    Guid RemediationId);

/// <summary>Builds the fix PR title, body (SRS A.3) and labels. No AI attribution lines, by design.</summary>
public static class PullRequestBody
{
    public static string Title(string incidentKey, string summary) => $"Sentinel fix for {incidentKey}: {summary}";

    public static IReadOnlyList<string> Labels(string incidentKey) => ["sentinel", $"incident:{incidentKey}"];

    public static string Marker(Guid remediationId) => $"{GitHubPipelineGateway.RemediationMarkerPrefix}{remediationId} -->";

    public static string Build(PullRequestBodyModel m)
    {
        var inv = CultureInfo.InvariantCulture;
        var change = new StringBuilder()
            .Append(inv, $"{m.FilesChanged} file{(m.FilesChanged == 1 ? "" : "s")}, {m.LinesChanged} line{(m.LinesChanged == 1 ? "" : "s")}");
        if (m.RegressionTests > 0)
        {
            change.Append(inv, $" + {m.RegressionTests} regression test{(m.RegressionTests == 1 ? "" : "s")}");
        }

        return new StringBuilder()
            .AppendLine(Title(m.IncidentKey, m.Summary).Insert(0, "## "))
            .AppendLine()
            .AppendLine(inv, $"**Root cause (confidence {m.Confidence.ToString("0.00", inv)}):** {m.RootCause}")
            .AppendLine()
            .AppendLine(inv, $"**Evidence:** {string.Join(", ", m.Evidence)}")
            .AppendLine()
            .AppendLine(inv, $"**Change:** {change}. **Sandbox:** {m.Passed} passed, {m.Failed} failed{(m.RegressionTests > 0 ? " (incl. regression)" : "")}.")
            .AppendLine()
            .AppendLine(inv, $"**Risk:** {m.Risk}. Labels: {string.Join(", ", Labels(m.IncidentKey))}")
            .AppendLine()
            .Append(Marker(m.RemediationId))
            .AppendLine()
            .ToString();
    }
}
