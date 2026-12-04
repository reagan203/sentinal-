using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using YamlDotNet.RepresentationModel;

namespace Sentinel.ContractTests.Contracts;

/// <summary>
/// CT-14: the live OpenAPI document (Microsoft.AspNetCore.OpenApi, from the real controllers) against
/// contracts/openapi.yaml: same (method, path) set and the same documented status codes per operation. Routes a later
/// task implements are listed in ct14-pending.json.
/// </summary>
[Trait("Category", "Contract")]
public sealed class OpenApiLiveDiffTests
{
    private const string Prefix = "/api/v1";

    [Fact]
    [Trait("Id", "CT-14")]
    public async Task LiveOpenApi_ComparedWithContract_MatchesExceptPendingRoutes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new DevelopmentApi();
        using var client = api.CreateClient();
        var live = Operations(JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", ct)));
        var spec = SpecOperations();
        var pending = Pending();
        var problems = new List<string>();

        foreach (var (route, codes) in spec)
        {
            if (live.TryGetValue(route, out var liveCodes))
            {
                if (pending.TryGetValue(route, out var task))
                {
                    problems.Add($"{route} is implemented but still listed as pending ({task}) in ct14-pending.json");
                }

                if (!liveCodes.SetEquals(codes))
                {
                    problems.Add($"{route} status codes differ: contract [{string.Join(",", codes.Order())}], live [{string.Join(",", liveCodes.Order())}]");
                }
            }
            else if (!pending.ContainsKey(route))
            {
                problems.Add($"{route} is in the contract but not implemented and not listed in ct14-pending.json");
            }
        }

        problems.AddRange(live.Keys.Where(r => !spec.ContainsKey(r)).Select(r => $"{r} is implemented but not in contracts/openapi.yaml"));
        problems.AddRange(pending.Keys.Where(r => !spec.ContainsKey(r)).Select(r => $"{r} in ct14-pending.json is not a contract route"));

        problems.ShouldBeEmpty(string.Join(Environment.NewLine, problems));
    }

    private static Dictionary<string, HashSet<string>> Operations(JsonDocument live)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var path in live.RootElement.GetProperty("paths").EnumerateObject())
        {
            if (!path.Name.StartsWith(Prefix + "/", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var op in path.Value.EnumerateObject().Where(o => o.Name != "parameters"))
            {
                var codes = op.Value.TryGetProperty("responses", out var responses)
                    ? responses.EnumerateObject().Select(r => r.Name).Where(c => c != "default").ToHashSet()
                    : [];
                result[$"{op.Name.ToUpperInvariant()} {path.Name[Prefix.Length..]}"] = codes;
            }
        }

        return result;
    }

    private static Dictionary<string, HashSet<string>> SpecOperations()
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(Path.Combine(TestFixtures.RepoRoot, "contracts", "openapi.yaml"));
        yaml.Load(reader);
        var paths = (YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode).Children[new YamlScalarNode("paths")];
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var path in paths.Children)
        {
            foreach (var op in ((YamlMappingNode)path.Value).Children.Where(o => ((YamlScalarNode)o.Key).Value != "parameters"))
            {
                var responses = (YamlMappingNode)((YamlMappingNode)op.Value).Children[new YamlScalarNode("responses")];
                result[$"{((YamlScalarNode)op.Key).Value!.ToUpperInvariant()} {((YamlScalarNode)path.Key).Value}"] =
                    responses.Children.Keys.Select(k => ((YamlScalarNode)k).Value!).ToHashSet();
            }
        }

        return result;
    }

    private static Dictionary<string, string> Pending()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ct14-pending.json")));
        return doc.RootElement.EnumerateObject().Where(p => !p.Name.StartsWith("//", StringComparison.Ordinal))
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
    }

    /// <summary>OpenAPI is mapped in Development only. No database is touched to render it.</summary>
    private sealed class DevelopmentApi : WebApplicationFactory<Sentinel.Api.Controllers.IngestController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("SENTINEL_JWT_KEY", "ct14-only-jwt-signing-key-0123456789abcdef");
        }
    }
}
