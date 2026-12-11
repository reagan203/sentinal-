using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class OpenAiLlmProvider(HttpClient httpClient, IOptions<OpenAiOptions> cfgOpts, ILogger<OpenAiLlmProvider> llmLogger)
    : HttpLlmProvider<OpenAiOptions>(httpClient, cfgOpts.Value, llmLogger)
{
    protected override string Vendor => "OpenAI";

    protected override HttpRequestMessage BuildRequest(LlmRequest llmReq)
    {
        var llmBody = new OpenAiRequest(_cfgOpts.cfgModel, [new OpenAiMessage("user", llmReq.Prompt)], _cfgOpts.cfgMaxTkn, _cfgOpts.cfgTemperature, new OpenAiFormat("json_object"));
        var httpReq = new HttpRequestMessage(HttpMethod.Post, _cfgOpts.Resolve("chat/completions")) { Content = JsonContent.Create(llmBody, options: _jsonOpts) };
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _cfgOpts.cfgApiKey);
        return httpReq;
    }

    protected override async Task<LlmResponse> ParseAsync(HttpContent httpBody, CancellationToken ct)
    {
        var llmResp = await httpBody.ReadFromJsonAsync<OpenAiResponse>(_jsonOpts, ct);
        var llmChoice = llmResp?.Choices?.FirstOrDefault() ?? throw new InvalidOperationException("OpenAI returned no choices");
        return new LlmResponse(
            Model: llmResp!.Model ?? _cfgOpts.cfgModel,
            Content: RequireText(llmChoice.Message?.Content, Vendor, llmChoice.FinishReason),
            InputTokens: llmResp.Usage?.PromptTokens ?? 0,
            OutputTokens: llmResp.Usage?.CompletionTokens ?? 0);
    }

    private sealed record OpenAiRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<OpenAiMessage> Messages,
        [property: JsonPropertyName("max_completion_tokens")] int MaxCompletionTokens,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("response_format")] OpenAiFormat ResponseFormat);

    private sealed record OpenAiMessage(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("content")] string? Content);

    private sealed record OpenAiFormat([property: JsonPropertyName("type")] string Type);

    private sealed record OpenAiResponse(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("choices")] IReadOnlyList<OpenAiChoice>? Choices,
        [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

    private sealed record OpenAiChoice(
        [property: JsonPropertyName("message")] OpenAiMessage? Message,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);

    private sealed record OpenAiUsage(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens);
}
