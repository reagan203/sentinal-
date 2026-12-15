using System.Globalization;
using System.Text.RegularExpressions;

namespace Sentinel.Agents;

public sealed partial record CodeLocation(string Path, string Method, int LineStart, int LineEnd)
{
    public string Format() =>
        string.Create(CultureInfo.InvariantCulture, $"{Path}:{Method} lines {LineStart}-{LineEnd}");

    public static CodeLocation? TryParse(string? rpoDescription)
    {
        if (string.IsNullOrWhiteSpace(rpoDescription)) return null;
        var rpoMatch = Shape().Match(rpoDescription.Trim());
        if (!rpoMatch.Success) return null;

        return new CodeLocation(
            rpoMatch.Groups["path"].Value,
            rpoMatch.Groups["method"].Value,
            int.Parse(rpoMatch.Groups["start"].Value, CultureInfo.InvariantCulture),
            int.Parse(rpoMatch.Groups["end"].Value, CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"^(?<path>[^:\s]+):(?<method>.*) lines (?<start>\d{1,7})-(?<end>\d{1,7})$", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
