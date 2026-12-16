using Sentinel.Domain;
using System.Xml;
using System.Xml.Linq;

namespace Sentinel.Infrastructure.Sandbox;

/// <summary>Totals and failures read from one or more TRX files.</summary>
/// <param name="Passed">Passed tests.</param>
/// <param name="Failed">Failed tests.</param>
/// <param name="Skipped">Skipped (NotExecuted) tests.</param>
/// <param name="Failures">Failing tests: fully qualified name and the first line of the error.</param>
public sealed record TrxSummary(int Passed, int Failed, int Skipped, IReadOnlyList<(string Name, string Error)> Failures)
{
    public static readonly TrxSummary Empty = new(0, 0, 0, []);

    public int Total => Passed + Failed + Skipped;

    public TrxSummary Add(TrxSummary other) =>
        new(Passed + other.Passed, Failed + other.Failed, Skipped + other.Skipped, [.. Failures, .. other.Failures]);
}

/// <summary>Reads Visual Studio TRX test results (namespace http://microsoft.com/schemas/VisualStudio/TeamTest/2010).</summary>
public static class TrxParser
{
    private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <summary>Parses one TRX document. Outcomes come from each UnitTestResult, not from the summary counters.</summary>
    public static TrxSummary Parse(Stream trx)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 * 1024 };
        using var reader = XmlReader.Create(trx, settings);
        var doc = XDocument.Load(reader);

        var names = doc.Descendants(Ns + "UnitTest")
            .Select(t => (Id: (string?)t.Attribute("id"), Method: t.Element(Ns + "TestMethod")))
            .Where(t => t.Id is not null && t.Method is not null)
            .GroupBy(t => t.Id!)
            .ToDictionary(g => g.Key, g =>
            {
                var m = g.First().Method!;
                var cls = ((string?)m.Attribute("className") ?? "").Split(',')[0].Trim();
                var name = (string?)m.Attribute("name") ?? "";
                return cls.Length > 0 && !name.StartsWith(cls + ".", StringComparison.Ordinal) ? $"{cls}.{name}" : name;
            });

        int passed = 0, failed = 0, skipped = 0;
        var failures = new List<(string, string)>();
        foreach (var result in doc.Descendants(Ns + "UnitTestResult"))
        {
            switch ((string?)result.Attribute("outcome"))
            {
                case "Passed":
                    passed++;
                    break;
                case "NotExecuted":
                case "Inconclusive":
                    skipped++;
                    break;
                default:
                    failed++;
                    var id = (string?)result.Attribute("testId") ?? "";
                    var name = names.TryGetValue(id, out var n) && n.Length > 0 ? n : (string?)result.Attribute("testName") ?? "(unknown test)";
                    var message = (string?)result.Element(Ns + "Output")?.Element(Ns + "ErrorInfo")?.Element(Ns + "Message") ?? "";
                    var first = message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
                    failures.Add((name, first.Truncate(SandboxOptions.MaxMessageLength)));
                    break;
            }
        }

        return new TrxSummary(passed, failed, skipped, failures);
    }
}
