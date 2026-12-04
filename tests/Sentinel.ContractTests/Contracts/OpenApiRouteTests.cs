using YamlDotNet.RepresentationModel;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-14 placeholder: lists the routes in contracts/openapi.yaml. The live-API diff arrives in PL-05.</summary>
[Trait("Category", "Contract")]
public sealed class OpenApiRouteTests
{
    internal static IReadOnlyList<(string Method, string Path)> SpecRoutes()
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(Path.Combine(TestFixtures.RepoRoot, "contracts", "openapi.yaml"));
        yaml.Load(reader);
        var paths = (YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode).Children[new YamlScalarNode("paths")];
        return paths.Children
            .SelectMany(p => ((YamlMappingNode)p.Value).Children.Keys.Select(m => (((YamlScalarNode)m).Value!.ToUpperInvariant(), ((YamlScalarNode)p.Key).Value!)))
            .ToList();
    }

    [Fact]
    [Trait("Id", "CT-14")]
    public void OpenApiSpec_Always_Lists42Routes()
    {
        var routes = SpecRoutes();
        routes.Count.ShouldBe(42);
        routes.Distinct().Count().ShouldBe(42);
    }
}
