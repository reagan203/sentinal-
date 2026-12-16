using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;
using Sentinel.Infrastructure.Fakes;
using Sentinel.Infrastructure.GitHub;
using Sentinel.IntegrationTests.Persistence;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Types;
using WireMock.Util;

namespace Sentinel.IntegrationTests.GitHub;

/// <summary>
/// A stateful stand-in for api.github.com on WireMock.Net (PL-14): refs, Git Data objects, pull requests, labels,
/// workflow dispatches and runs for one repository (acme/payments). Every request is kept, so tests can assert that
/// a retry made no create calls.
/// </summary>
public sealed partial class FakeGitHub : IDisposable
{
    public const string Owner = "acme";
    public const string Repo = "payments";
    public const string Token = "ghs_test-installation-token-0123456789";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _refs = new(StringComparer.Ordinal);
    private readonly List<JsonObject> _pulls = [];
    private readonly HashSet<string> _labels = new(StringComparer.Ordinal) { "sentinel" };
    private readonly Dictionary<long, JsonObject> _runs = [];
    private readonly Dictionary<long, List<JsonObject>> _jobs = [];
    private int _nextPr = 57;
    private long _nextRun = 1188233;
    private int _nextSha;

    public FakeGitHub()
    {
        Server = WireMockServer.Start();
        Server.Given(Request.Create().UsingAnyMethod().WithPath(new WireMock.Matchers.RegexMatcher(".*")))
            .RespondWith(Response.Create().WithCallback(Handle));
    }

    public WireMockServer Server { get; }

    public string BaseUrl => Server.Url! + "/";

    /// <summary>Every request seen: "POST /repos/acme/payments/pulls".</summary>
    public ConcurrentQueue<(string Call, string Body, string? Authorization)> Calls { get; } = new();

    public IReadOnlyList<JsonObject> Pulls { get { lock (_gate) { return _pulls.ToList(); } } }

    public IReadOnlyDictionary<string, string> Refs { get { lock (_gate) { return new Dictionary<string, string>(_refs); } } }

    public IReadOnlyCollection<long> RunIds { get { lock (_gate) { return _runs.Keys.ToList(); } } }

    public int Count(string method, string pathPrefix) => Calls.Count(c => c.Call.StartsWith($"{method} {pathPrefix}", StringComparison.Ordinal));

    /// <summary>Adds a run with jobs in the given GitHub statuses/conclusions; returns its id.</summary>
    public long AddRun(string workflow, string status, string? conclusion, params (string Name, string Status, string? Conclusion)[] jobs)
    {
        lock (_gate)
        {
            var id = _nextRun++;
            _runs[id] = Run(id, workflow, workflow, status, conclusion);
            _jobs[id] = jobs.Select(j => Job(id, j.Name, j.Status, j.Conclusion)).ToList();
            return id;
        }
    }

    /// <summary>Moves every run one step: queued → in_progress → completed (success).</summary>
    public void Advance()
    {
        lock (_gate)
        {
            foreach (var run in _runs.Values)
            {
                (run["status"], run["conclusion"]) = run["status"]!.GetValue<string>() switch
                {
                    "queued" => ((JsonNode?)"in_progress", (JsonNode?)null),
                    "in_progress" => ("completed", "success"),
                    _ => (run["status"], run["conclusion"]),
                };
            }
        }
    }

    /// <summary>A gateway wired to this fake: token auth, a stub workspace, the real IdempotencyStore on <paramref name="connectionString"/>.</summary>
    public GitHubPipelineGateway CreateGateway(string connectionString, IPatchWorkspace? workspace = null)
    {
        var options = Options.Create(new GitHubOptions
        {
            ApiBaseUrl = BaseUrl, Repository = $"{Owner}/{Repo}", Token = Token, DispatchRunLookup = TimeSpan.FromSeconds(2),
        });
        var clock = new SystemClock();
        var http = new SimpleHttpClientFactory();
        var tokens = new GitHubTokenProvider(options, http, clock);
        var factory = PostgresFixture.CreateFactory(connectionString);
        return new GitHubPipelineGateway(new GitHubApiClient(http, tokens, options), workspace ?? new StubWorkspace(), new IdempotencyStore(factory, clock),
            factory, options, clock, NullLogger<GitHubPipelineGateway>.Instance);
    }

    public void Dispose() => Server.Stop();

    private IResponseMessage Handle(IRequestMessage request)
    {
        var path = request.Path;
        var method = request.Method.ToUpperInvariant();
        var query = request.Query ?? new Dictionary<string, WireMockList<string>>();
        var body = request.Body ?? string.Empty;
        var auth = request.Headers?.TryGetValue("Authorization", out var a) == true ? a.FirstOrDefault() : null;
        Calls.Enqueue(($"{method} {path}", body, auth));
        if (auth != $"Bearer {Token}")
        {
            return Json(401, new JsonObject { ["message"] = "Bad credentials" });
        }

        var prefix = $"/repos/{Owner}/{Repo}";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return Json(404, new JsonObject { ["message"] = "Not Found" });
        }

        var rest = path[prefix.Length..];
        var input = string.IsNullOrEmpty(body) ? new JsonObject() : JsonNode.Parse(body)!.AsObject();
        lock (_gate)
        {
            switch (method)
            {
                case "GET" when rest.StartsWith("/git/commits/", StringComparison.Ordinal):
                    return Json(200, new JsonObject { ["sha"] = rest["/git/commits/".Length..], ["tree"] = new JsonObject { ["sha"] = "base-tree" } });
                case "POST" when rest == "/git/blobs":
                    return Json(201, new JsonObject { ["sha"] = NextSha("blob") });
                case "POST" when rest == "/git/trees":
                    return Json(201, new JsonObject { ["sha"] = NextSha("tree") });
                case "POST" when rest == "/git/commits":
                    return Json(201, new JsonObject { ["sha"] = NextSha("commit") });
                case "GET" when rest.StartsWith("/git/ref/heads/", StringComparison.Ordinal):
                    var branch = Uri.UnescapeDataString(rest["/git/ref/heads/".Length..]);
                    return _refs.TryGetValue(branch, out var refSha)
                        ? Json(200, new JsonObject { ["ref"] = $"refs/heads/{branch}", ["object"] = new JsonObject { ["sha"] = refSha } })
                        : Json(404, new JsonObject { ["message"] = "Not Found" });
                case "POST" when rest == "/git/refs":
                    var name = input["ref"]!.GetValue<string>()["refs/heads/".Length..];
                    if (_refs.ContainsKey(name))
                    {
                        return Json(422, new JsonObject { ["message"] = "Reference already exists" });
                    }

                    _refs[name] = input["sha"]!.GetValue<string>();
                    UpdatePullHeads(name);
                    return Json(201, new JsonObject { ["ref"] = $"refs/heads/{name}" });
                case "PATCH" when rest.StartsWith("/git/refs/heads/", StringComparison.Ordinal):
                    var updated = Uri.UnescapeDataString(rest["/git/refs/heads/".Length..]);
                    if (!_refs.ContainsKey(updated))
                    {
                        return Json(422, new JsonObject { ["message"] = "Reference does not exist" });
                    }

                    _refs[updated] = input["sha"]!.GetValue<string>();
                    UpdatePullHeads(updated);
                    return Json(200, new JsonObject { ["ref"] = $"refs/heads/{updated}" });
                case "GET" when rest == "/pulls":
                    var head = query.TryGetValue("head", out var h) ? h.FirstOrDefault() : null;
                    var state = query.TryGetValue("state", out var st) ? st.FirstOrDefault() : "open";
                    var list = new JsonArray(_pulls.Where(p => p["state"]!.GetValue<string>() == state
                        && (head is null || $"{Owner}:{p["head"]!["ref"]!.GetValue<string>()}" == head)).Select(p => (JsonNode)p.DeepClone()).ToArray());
                    return Json(200, list);
                case "POST" when rest == "/pulls":
                    var headRef = input["head"]!.GetValue<string>();
                    if (!_refs.TryGetValue(headRef, out var headSha))
                    {
                        return Json(422, new JsonObject { ["message"] = "Validation Failed", ["errors"] = new JsonArray(new JsonObject { ["field"] = "head" }) });
                    }

                    if (_pulls.Any(p => p["head"]!["ref"]!.GetValue<string>() == headRef && p["state"]!.GetValue<string>() == "open"))
                    {
                        return Json(422, new JsonObject { ["message"] = "Validation Failed", ["errors"] = new JsonArray(new JsonObject { ["message"] = "A pull request already exists" }) });
                    }

                    var number = _nextPr++;
                    var pr = new JsonObject
                    {
                        ["number"] = number, ["state"] = "open", ["title"] = input["title"]!.DeepClone(), ["body"] = input["body"]!.DeepClone(),
                        ["base"] = new JsonObject { ["ref"] = input["base"]!.DeepClone() },
                        ["head"] = new JsonObject { ["ref"] = headRef, ["sha"] = headSha },
                        ["html_url"] = $"https://github.com/{Owner}/{Repo}/pull/{number}", ["labels"] = new JsonArray(),
                    };
                    _pulls.Add(pr);
                    // Opening the PR triggers payments-ci, as on GitHub.
                    var ci = _nextRun++;
                    _runs[ci] = Run(ci, "payments-ci", "payments-ci", "queued", null);
                    _jobs[ci] = [Job(ci, "build-test", "queued", null)];
                    return Json(201, pr.DeepClone());
                case "POST" when rest == "/labels":
                    var label = input["name"]!.GetValue<string>();
                    return _labels.Add(label) ? Json(201, new JsonObject { ["name"] = label }) : Json(422, new JsonObject { ["message"] = "Validation Failed" });
                case "POST" when IssueLabels().Match(rest) is { Success: true } m:
                    var target = _pulls.FirstOrDefault(p => p["number"]!.GetValue<int>() == int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
                    if (target is null)
                    {
                        return Json(404, new JsonObject { ["message"] = "Not Found" });
                    }

                    foreach (var l in input["labels"]!.AsArray().Select(l => l!.GetValue<string>()))
                    {
                        if (!target["labels"]!.AsArray().Any(x => x!["name"]!.GetValue<string>() == l))
                        {
                            target["labels"]!.AsArray().Add(new JsonObject { ["name"] = l });
                        }
                    }

                    return Json(200, target["labels"]!.DeepClone());
                case "POST" when WorkflowDispatch().Match(rest) is { Success: true } d:
                    var workflow = Uri.UnescapeDataString(d.Groups[1].Value);
                    var inputs = input["inputs"]!.AsObject();
                    var id = _nextRun++;
                    var title = $"rollback {inputs["image_tag"]?.GetValue<string>()} {inputs["idempotency_key"]?.GetValue<string>()}";
                    _runs[id] = Run(id, "payments-rollback", title, "queued", null, workflow);
                    _jobs[id] = [Job(id, "rollback", "queued", null)];
                    return new ResponseMessage { StatusCode = 204 };
                case "GET" when WorkflowRuns().Match(rest) is { Success: true } w:
                    var wf = Uri.UnescapeDataString(w.Groups[1].Value);
                    var runs = new JsonArray(_runs.Values.Where(r => r["path"]!.GetValue<string>().EndsWith(wf, StringComparison.Ordinal)).Select(r => (JsonNode)r.DeepClone()).ToArray());
                    return Json(200, new JsonObject { ["total_count"] = runs.Count, ["workflow_runs"] = runs });
                case "GET" when RunJobs().Match(rest) is { Success: true } j:
                    var jobsOf = long.Parse(j.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return _jobs.TryGetValue(jobsOf, out var jobList)
                        ? Json(200, new JsonObject { ["total_count"] = jobList.Count, ["jobs"] = new JsonArray(jobList.Select(x => (JsonNode)x.DeepClone()).ToArray()) })
                        : Json(404, new JsonObject { ["message"] = "Not Found" });
                case "GET" when RunById().Match(rest) is { Success: true } r:
                    var runId = long.Parse(r.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return _runs.TryGetValue(runId, out var run) ? Json(200, run.DeepClone()) : Json(404, new JsonObject { ["message"] = "Not Found" });
                default:
                    return Json(404, new JsonObject { ["message"] = $"FakeGitHub does not know {method} {rest}" });
            }
        }
    }

    private void UpdatePullHeads(string branch)
    {
        foreach (var p in _pulls.Where(p => p["head"]!["ref"]!.GetValue<string>() == branch))
        {
            p["head"]!["sha"] = _refs[branch];
        }
    }

    private string NextSha(string kind) => $"{kind}{++_nextSha:D4}".PadRight(40, '0')[..40];

    private static JsonObject Run(long id, string name, string title, string status, string? conclusion, string? workflowFile = null) => new()
    {
        ["id"] = id, ["name"] = name, ["display_title"] = title, ["status"] = status, ["conclusion"] = conclusion,
        ["path"] = $".github/workflows/{workflowFile ?? (name == "payments-ci" ? "ci.yml" : name + ".yml")}",
        ["html_url"] = $"https://github.com/{Owner}/{Repo}/actions/runs/{id}", ["event"] = "workflow_dispatch",
        ["created_at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
    };

    private static JsonObject Job(long runId, string name, string status, string? conclusion) => new()
    {
        ["id"] = runId * 10 + name.Length, ["run_id"] = runId, ["name"] = name, ["status"] = status, ["conclusion"] = conclusion,
        ["html_url"] = $"https://github.com/{Owner}/{Repo}/actions/runs/{runId}/job/{runId * 10 + name.Length}",
    };

    private static ResponseMessage Json(int status, JsonNode body)
    {
        var message = new ResponseMessage
        {
            StatusCode = status,
            BodyData = new BodyData { BodyAsString = body.ToJsonString(), DetectedBodyType = BodyType.String, Encoding = System.Text.Encoding.UTF8 },
        };
        message.AddHeader("Content-Type", "application/json; charset=utf-8");
        return message;
    }

    [GeneratedRegex(@"^/issues/(\d+)/labels$")]
    private static partial Regex IssueLabels();

    [GeneratedRegex(@"^/actions/workflows/([^/]+)/dispatches$")]
    private static partial Regex WorkflowDispatch();

    [GeneratedRegex(@"^/actions/workflows/([^/]+)/runs$")]
    private static partial Regex WorkflowRuns();

    [GeneratedRegex(@"^/actions/runs/(\d+)/jobs$")]
    private static partial Regex RunJobs();

    [GeneratedRegex(@"^/actions/runs/(\d+)$")]
    private static partial Regex RunById();

    private sealed class SimpleHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromSeconds(30) };
    }
}

/// <summary>Stands in for the git workspace: writes "patched {path}" for every file the diff adds or changes.</summary>
public sealed class StubWorkspace : IPatchWorkspace
{
    public int Created { get; private set; }

    public Task<WorkspaceHandle> CreateAsync(string repoId, string baseSha, string unifiedDiff, IReadOnlyList<string> allowedRoots, CancellationToken ct)
    {
        Created++;
        var dir = Directory.CreateTempSubdirectory("sentinel-stub-ws-").FullName;
        foreach (var change in UnifiedDiffPaths.Parse(unifiedDiff).Where(c => !c.Deleted))
        {
            var file = Path.Combine(dir, change.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"patched {change.Path}\n");
        }

        return Task.FromResult(new WorkspaceHandle(dir, () =>
        {
            Directory.Delete(dir, recursive: true);
            return ValueTask.CompletedTask;
        }));
    }
}
