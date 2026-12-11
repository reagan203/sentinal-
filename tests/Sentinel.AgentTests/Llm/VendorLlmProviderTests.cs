using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sentinel.Agents;
using Sentinel.Agents.Llm;
using Sentinel.Contracts;

namespace Sentinel.AgentTests.Llm;

[Trait("Category", "Agent")]
public sealed class VendorLlmProviderTests
{
    private sealed class StubHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private int _next;
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct));
            return responses[Math.Min(_next++, responses.Length - 1)];
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, object body) =>
        new(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static readonly LlmRequest llmReq = new("DiagnosisAgent", "prompt");

    private static AnthropicLlmProvider Anthropic(StubHandler h) =>
        new(new HttpClient(h), Options.Create(new AnthropicOptions { cfgApiKey = "ak-secret", cfgModel = "claude-test", cfgRetryBaseMs = 0 }), NullLogger<AnthropicLlmProvider>.Instance);

    private static OpenAiLlmProvider OpenAi(StubHandler h) =>
        new(new HttpClient(h), Options.Create(new OpenAiOptions { cfgApiKey = "ok-secret", cfgModel = "gpt-test", cfgRetryBaseMs = 0 }), NullLogger<OpenAiLlmProvider>.Instance);

    [Fact]
    [Trait("Id", "AI-T108")]
    public async Task Anthropic_SendsMessagesRequest_ParsesTextAndUsage()
    {
        var h = new StubHandler(Json(HttpStatusCode.OK, new
        {
            model = "claude-test", stop_reason = "end_turn",
            content = new object[] { new { type = "text", text = "{\"a\":" }, new { type = "text", text = "1}" } },
            usage = new { input_tokens = 12, output_tokens = 5 },
        }));
        var llmResp = await Anthropic(h).CompleteAsync(llmReq, CancellationToken.None);

        llmResp.Content.ShouldBe("{\"a\":1}");
        llmResp.InputTokens.ShouldBe(12);
        llmResp.OutputTokens.ShouldBe(5);
        var httpReq = h.Requests.ShouldHaveSingleItem();
        httpReq.RequestUri!.ToString().ShouldBe("https://api.anthropic.com/v1/messages");
        httpReq.Headers.GetValues("x-api-key").ShouldBe(["ak-secret"]);
        httpReq.Headers.GetValues("anthropic-version").ShouldBe([AnthropicOptions.ApiVersion]);
        using var llmBody = JsonDocument.Parse(h.Bodies[0]);
        llmBody.RootElement.GetProperty("model").GetString().ShouldBe("claude-test");
        llmBody.RootElement.GetProperty("messages")[0].GetProperty("content").GetString().ShouldBe("prompt");
    }

    [Fact]
    [Trait("Id", "AI-T109")]
    public async Task Anthropic_Overloaded529_RetriesThenSucceeds()
    {
        var h = new StubHandler(
            new HttpResponseMessage((HttpStatusCode)529),
            Json(HttpStatusCode.OK, new { content = new[] { new { type = "text", text = "{}" } }, usage = new { input_tokens = 1, output_tokens = 1 } }));
        (await Anthropic(h).CompleteAsync(llmReq, CancellationToken.None)).Content.ShouldBe("{}");
        h.Requests.Count.ShouldBe(2);
    }

    [Fact]
    [Trait("Id", "AI-T110")]
    public async Task OpenAi_SendsChatCompletion_ParsesChoiceAndUsage()
    {
        var h = new StubHandler(Json(HttpStatusCode.OK, new
        {
            model = "gpt-test",
            choices = new[] { new { message = new { role = "assistant", content = "{\"b\":2}" }, finish_reason = "stop" } },
            usage = new { prompt_tokens = 9, completion_tokens = 4 },
        }));
        var llmResp = await OpenAi(h).CompleteAsync(llmReq, CancellationToken.None);

        llmResp.Content.ShouldBe("{\"b\":2}");
        llmResp.InputTokens.ShouldBe(9);
        llmResp.OutputTokens.ShouldBe(4);
        var httpReq = h.Requests.ShouldHaveSingleItem();
        httpReq.RequestUri!.ToString().ShouldBe("https://api.openai.com/v1/chat/completions");
        httpReq.Headers.Authorization!.ToString().ShouldBe("Bearer ok-secret");
        using var llmBody = JsonDocument.Parse(h.Bodies[0]);
        llmBody.RootElement.GetProperty("response_format").GetProperty("type").GetString().ShouldBe("json_object");
    }

    [Fact]
    [Trait("Id", "AI-T111")]
    public async Task Vendors_EmptyOrUnauthorized_FailWithoutLeakingKey()
    {
        await Should.ThrowAsync<InvalidOperationException>(() => OpenAi(new StubHandler(Json(HttpStatusCode.OK, new { choices = Array.Empty<object>() }))).CompleteAsync(llmReq, CancellationToken.None));
        await Should.ThrowAsync<InvalidOperationException>(() => Anthropic(new StubHandler(Json(HttpStatusCode.OK, new { content = Array.Empty<object>(), stop_reason = "max_tokens" }))).CompleteAsync(llmReq, CancellationToken.None));
        var ex = await Should.ThrowAsync<HttpRequestException>(() => Anthropic(new StubHandler(new HttpResponseMessage(HttpStatusCode.Unauthorized))).CompleteAsync(llmReq, CancellationToken.None));
        ex.Message.ShouldNotContain("ak-secret");
    }

    [Theory]
    [Trait("Id", "AI-T112")]
    [InlineData("Anthropic", typeof(AnthropicLlmProvider))]
    [InlineData("OpenAI", typeof(OpenAiLlmProvider))]
    [InlineData(null, typeof(GeminiLlmProvider))]
    public void Registration_ProviderSetting_PicksVendor(string? llmVendor, Type llmExpected)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sentinel:Adapters:Llm"] = "Real",
            [LlmHttpOptions.VendorKey] = llmVendor,
            ["Sentinel:Gemini:cfgApiKey"] = "g",
            ["Sentinel:Anthropic:cfgApiKey"] = "a",
            ["Sentinel:OpenAI:cfgApiKey"] = "o",
        }).Build();
        var svcColl = new ServiceCollection().AddLogging();
        svcColl.AddSentinelOrchestration(cfg);
        using var sp = svcColl.BuildServiceProvider();
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService(llmExpected).ShouldNotBeNull();
        scope.ServiceProvider.GetRequiredService<ILlmProvider>().ShouldBeOfType<MeteredLlmProvider>();
    }

    [Fact]
    [Trait("Id", "AI-T113")]
    public void Options_Validate_SameRulesForAllVendors()
    {
        new AnthropicOptions { cfgApiKey = "k" }.Validate().ShouldBeEmpty();
        new OpenAiOptions { cfgApiKey = "k" }.Validate().ShouldBeEmpty();
        new OpenAiOptions { cfgEndpoint = "http://insecure" }.Validate().ShouldContain(e => e.Contains("Sentinel:OpenAI:cfgApiKey"));
        new AnthropicOptions { cfgApiKey = "k", cfgEndpoint = "http://insecure" }.Validate().ShouldContain(e => e.Contains("https"));
    }
}
