using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Agents.Llm;
using Sentinel.Contracts;

namespace Sentinel.AgentTests.Llm;

[Trait("Category", "Agent")]
public sealed class GeminiLlmProviderTests
{
    private sealed class StubHandler(params Func<HttpRequestMessage, Task<HttpResponseMessage>>[] steps) : HttpMessageHandler
    {
        private int _next;
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            var step = steps[Math.Min(_next++, steps.Length - 1)];
            return await step(request);
        }
    }

    private static readonly GeminiOptions Opts = new() { cfgApiKey = "secret-key", cfgModel = "gemini-test", cfgRetryBaseMs = 0, cfgTimeoutSecs = 5 };

    private static Func<HttpRequestMessage, Task<HttpResponseMessage>> Json(HttpStatusCode code, object body) =>
        _ => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });

    private static object Answer(params string[] parts) => new
    {
        candidates = new[] { new { content = new { role = "model", parts = parts.Select(p => new { text = p }).ToArray() }, finishReason = "STOP" } },
        usageMetadata = new { promptTokenCount = 11, candidatesTokenCount = 7 },
    };

    private static (GeminiLlmProvider Sut, StubHandler Handler) Make(GeminiOptions? opts, params Func<HttpRequestMessage, Task<HttpResponseMessage>>[] steps)
    {
        var handler = new StubHandler(steps);
        return (new GeminiLlmProvider(new HttpClient(handler), Options.Create(opts ?? Opts), NullLogger<GeminiLlmProvider>.Instance), handler);
    }

    private static Task<LlmResponse> Call(GeminiLlmProvider sut, CancellationToken ct = default) =>
        sut.CompleteAsync(new LlmRequest("DiagnosisAgent", "prompt"), ct);

    [Fact]
    [Trait("Id", "AI-G01")]
    public async Task Success_JoinsParts_AndReportsTokens()
    {
        var (sut, _) = Make(null, Json(HttpStatusCode.OK, Answer("{\"a\":", "1}")));
        var resp = await Call(sut);
        resp.Content.ShouldBe("{\"a\":1}");
        resp.InputTokens.ShouldBe(11);
        resp.OutputTokens.ShouldBe(7);
        resp.Model.ShouldBe("gemini-test");
    }

    [Fact]
    [Trait("Id", "AI-G02")]
    public async Task ApiKey_GoesInHeader_NeverInUrl()
    {
        var (sut, h) = Make(null, Json(HttpStatusCode.OK, Answer("{}")));
        await Call(sut);
        var req = h.Requests.ShouldHaveSingleItem();
        req.RequestUri!.ToString().ShouldNotContain("secret-key");
        req.RequestUri.ToString().ShouldEndWith("models/gemini-test:generateContent");
        req.Headers.GetValues("x-goog-api-key").ShouldBe(["secret-key"]);
    }

    [Fact]
    [Trait("Id", "AI-G03")]
    public async Task RequestBody_AsksForJson_WithConfiguredLimits()
    {
        var (sut, h) = Make(null, Json(HttpStatusCode.OK, Answer("{}")));
        await Call(sut);
        var cfg = JsonDocument.Parse(h.Bodies[0]).RootElement.GetProperty("generationConfig");
        cfg.GetProperty("responseMimeType").GetString().ShouldBe("application/json");
        cfg.GetProperty("maxOutputTokens").GetInt32().ShouldBe(Opts.cfgMaxTkn);
    }

    [Theory]
    [Trait("Id", "AI-G03b")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/")]
    public async Task Endpoint_WithOrWithoutTrailingSlash_KeepsVersionPath(string endpoint)
    {
        var (sut, h) = Make(new GeminiOptions { cfgApiKey = "k", cfgModel = "m", cfgEndpoint = endpoint }, Json(HttpStatusCode.OK, Answer("{}")));
        await Call(sut);
        h.Requests[0].RequestUri!.ToString().ShouldBe("https://generativelanguage.googleapis.com/v1beta/models/m:generateContent");
    }

    [Theory]
    [Trait("Id", "AI-G04")]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TransientStatus_IsRetried(HttpStatusCode code)
    {
        var (sut, h) = Make(null, Json(code, new { }), Json(HttpStatusCode.OK, Answer("{}")));
        (await Call(sut)).Content.ShouldBe("{}");
        h.Requests.Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-G05")]
    public async Task TransientStatus_GivesUpAfterMaxAttempts()
    {
        var (sut, h) = Make(null, Json(HttpStatusCode.ServiceUnavailable, new { }));
        await Should.ThrowAsync<HttpRequestException>(() => Call(sut));
        h.Requests.Count.ShouldBe(Opts.cfgMaxAttempts);
    }

    [Theory]
    [Trait("Id", "AI-G06")]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ClientErrors_AreNotRetried(HttpStatusCode code)
    {
        var (sut, h) = Make(null, Json(code, new { }));
        var ex = await Should.ThrowAsync<HttpRequestException>(() => Call(sut));
        ex.StatusCode.ShouldBe(code);
        ex.Message.ShouldNotContain("secret-key");
        h.Requests.Count.ShouldBe(1);
    }

    [Fact]
    [Trait("Id", "AI-G07")]
    public async Task NoCandidates_Throws_WithBlockReason()
    {
        var (sut, _) = Make(null, Json(HttpStatusCode.OK, new { promptFeedback = new { blockReason = "SAFETY" } }));
        (await Should.ThrowAsync<InvalidOperationException>(() => Call(sut))).Message.ShouldContain("SAFETY");
    }

    [Fact]
    [Trait("Id", "AI-G08")]
    public async Task EmptyAnswer_Throws()
    {
        var (sut, _) = Make(null, Json(HttpStatusCode.OK, Answer("")));
        await Should.ThrowAsync<InvalidOperationException>(() => Call(sut));
    }

    [Fact]
    [Trait("Id", "AI-G09")]
    public async Task Timeout_BecomesTimeoutException_AfterRetries()
    {
        var opts = new GeminiOptions { cfgApiKey = "k", cfgTimeoutSecs = 1, cfgMaxAttempts = 2, cfgRetryBaseMs = 0 };
        var handler = new HangingHandler();
        var sut = new GeminiLlmProvider(new HttpClient(handler), Options.Create(opts), NullLogger<GeminiLlmProvider>.Instance);
        await Should.ThrowAsync<TimeoutException>(() => Call(sut));
        handler.Calls.ShouldBe(2);
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    [Trait("Id", "AI-G10")]
    public async Task CallerCancellation_PropagatesAsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (sut, _) = Make(null, Json(HttpStatusCode.OK, Answer("{}")));
        await Should.ThrowAsync<OperationCanceledException>(() => Call(sut, cts.Token));
    }

    [Fact]
    [Trait("Id", "AI-G11")]
    public void Options_Validate_FlagsMissingKeyAndBadValues()
    {
        new GeminiOptions { cfgApiKey = "k" }.Validate().ShouldBeEmpty();
        var bad = new GeminiOptions { cfgApiKey = " ", cfgEndpoint = "http://insecure/", cfgTimeoutSecs = 0, cfgTemperature = 3, cfgMaxAttempts = 0 }.Validate().ToList();
        bad.Count.ShouldBe(5);
    }
}
