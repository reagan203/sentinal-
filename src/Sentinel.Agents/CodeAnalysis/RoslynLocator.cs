using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sentinel.Agents.CodeAnalysis;

public static class RoslynLocator
{
    private const int rpoMaxSourceChars = 500_000;

    public static CodeLocation? Locate(string rpoPath, string rpoSource, string? rpoMethodHint, int rpoLineHint)
    {
        if (string.IsNullOrEmpty(rpoSource) || rpoSource.Length > rpoMaxSourceChars) return null;

        var rpoRoot = CSharpSyntaxTree.ParseText(rpoSource).GetRoot();
        var rpoMembers = rpoRoot.DescendantNodes()
            .Where(n => n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax)
            .Select(n => (Node: n, Name: NameOf(n), Span: n.GetLocation().GetLineSpan()))
            .Select(m => (m.Node, m.Name, Start: m.Span.StartLinePosition.Line + 1, End: m.Span.EndLinePosition.Line + 1))
            .ToList();
        if (rpoMembers.Count == 0) return null;

        var rpoHint = rpoMethodHint ?? string.Empty;
        var rpoByName = rpoMembers.Where(m => m.Name.Length > 0 && ContainsIdentifier(rpoHint, ShortName(m.Name))).ToList();
        if (rpoByName.Count == 0 && rpoLineHint <= 0) return null;

        var rpoPool = rpoByName.Count > 0 ? rpoByName : rpoMembers;
        var rpoBest = rpoPool
            .Where(m => rpoLineHint <= 0 || (m.Start <= rpoLineHint && rpoLineHint <= m.End))
            .OrderBy(m => m.End - m.Start)
            .FirstOrDefault();
        if (rpoBest.Node is null)
        {
            if (rpoByName.Count == 0) return null;
            rpoBest = rpoByName[0];
        }

        return new CodeLocation(rpoPath, rpoBest.Name, rpoBest.Start, rpoBest.End);
    }

    private static string NameOf(SyntaxNode rpoNode)
    {
        var rpoOwn = rpoNode switch
        {
            MethodDeclarationSyntax m => m.Identifier.Text,
            ConstructorDeclarationSyntax c => c.Identifier.Text,
            LocalFunctionStatementSyntax l => l.Identifier.Text,
            AccessorDeclarationSyntax a when a.Parent?.Parent is PropertyDeclarationSyntax p => $"{p.Identifier.Text}.{a.Keyword.Text}",
            _ => string.Empty,
        };
        var rpoType = rpoNode.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text;
        return rpoType is null || rpoOwn.Length == 0 ? rpoOwn : $"{rpoType}.{rpoOwn}";
    }

    private static string ShortName(string rpoName)
    {
        var rpoParts = rpoName.Split('.');
        return rpoParts.Length >= 2 && rpoParts[^1] is "get" or "set" or "init" ? rpoParts[^2] : rpoParts[^1];
    }

    private static bool ContainsIdentifier(string rpoText, string rpoIdentifier)
    {
        for (var rpoAt = rpoText.IndexOf(rpoIdentifier, StringComparison.Ordinal); rpoAt >= 0; rpoAt = rpoText.IndexOf(rpoIdentifier, rpoAt + 1, StringComparison.Ordinal))
        {
            var rpoBefore = rpoAt == 0 || !SyntaxFacts.IsIdentifierPartCharacter(rpoText[rpoAt - 1]);
            var rpoAfterAt = rpoAt + rpoIdentifier.Length;
            var rpoAfter = rpoAfterAt >= rpoText.Length || !SyntaxFacts.IsIdentifierPartCharacter(rpoText[rpoAfterAt]);
            if (rpoBefore && rpoAfter) return true;
        }

        return false;
    }
}
