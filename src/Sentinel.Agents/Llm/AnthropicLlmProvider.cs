using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class AnthropicLlmProvider(HttpClient httpClient, IOptions<AnthropicOptions> cfgOpts, ILogger<AnthropicLlmProvider> llmLogger)
    : HttpLlmProvider<AnthropicOptions>(httpClient, cfgOpts.Value, llmLogger)
{
    protected override string Vendor => "Anthropic";

    protected override HttpRequestMessage BuildRequest(LlmRequest llmReq)
    {
        var llmBody = new AnthropicRequest(_cfgOpts.cfgModel, _cfgOpts.cfgMaxTkn, _cfgOpts.cfgTemperature, [new AnthropicMessage("user", llmReq.Prompt)]);
        var httpReq = new HttpRequestMessage(HttpMethod.Post, _cfgOpts.Resolve("messages")) { Content = JsonContent.Create(llmBody, options: _jsonOpts) };
        httpReq.Headers.Add("x-api-key", _cfgOpts.cfgApiKey);
        httpReq.Headers.Add("anthropic-version", AnthropicOptions.ApiVersion);
        return httpReq;
    }

    protected override async Task<LlmResponse> ParseAsync(HttpContent httpBody, CancellationToken ct)
    {
        var llmResp = await httpBody.ReadFromJsonAsync<AnthropicResponse>(_jsonOpts, ct)
            ?? throw new InvalidOperationException("Anthropic returned an empty body");
        var llmText = string.Concat(llmResp.Content?.Where(c => c.Type == "text").Select(c => c.Text) ?? []);
        return new LlmResponse(
            Model: llmResp.Model ?? _cfgOpts.cfgModel,
            Content: RequireText(llmText, Vendor, llmResp.StopReason),
            InputTokens: llmResp.Usage?.InputTokens ?? 0,
            OutputTokens: llmResp.Usage?.OutputTokens ?? 0);
    }

    private sealed record AnthropicRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("messages")] IReadOnlyList<AnthropicMessage> Messages);

    private sealed record AnthropicMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record AnthropicResponse(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("content")] IReadOnlyList<AnthropicBlock>? Content,
        [property: JsonPropertyName("stop_reason")] string? StopReason,
        [property: JsonPropertyName("usage")] AnthropicUsage? Usage);

    private sealed record AnthropicBlock(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("text")] string? Text);

    private sealed record AnthropicUsage(
        [property: JsonPropertyName("input_tokens")] int InputTokens,
        [property: JsonPropertyName("output_tokens")] int OutputTokens);
}
