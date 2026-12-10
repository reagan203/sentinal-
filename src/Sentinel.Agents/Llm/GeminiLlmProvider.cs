using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed class GeminiLlmProvider : ILlmProvider
{
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _cfgOpts;
    private static readonly JsonSerializerOptions _jsonOpts = new(JsonSerializerDefaults.Web);

    public GeminiLlmProvider(HttpClient httpClient, IOptions<GeminiOptions> cfgOpts)
    {
        _httpClient = httpClient;
        _cfgOpts = cfgOpts.Value;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        var llmUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{_cfgOpts.cfgModel}:generateContent?key={_cfgOpts.cfgApiKey}";

        var llmBody = new GeminiRequest(
            Contents: [new GeminiContent("user", [new GeminiPart(llmReq.Prompt)])],
            GenerationConfig: new GeminiGenerationConfig(_cfgOpts.cfgMaxTkn));

        using var ctsSrc = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ctsSrc.CancelAfter(TimeSpan.FromSeconds(_cfgOpts.cfgTimeoutSecs));

        var httpResp = await _httpClient.PostAsJsonAsync(llmUrl, llmBody, _jsonOpts, ctsSrc.Token);
        httpResp.EnsureSuccessStatusCode();

        var llmResp = await httpResp.Content.ReadFromJsonAsync<GeminiResponse>(_jsonOpts, ctsSrc.Token)
            ?? throw new InvalidOperationException("Empty response from Gemini API");

        var llmCandidate = llmResp.Candidates?.FirstOrDefault()
            ?? throw new InvalidOperationException("No candidates in Gemini response");

        var llmContent = llmCandidate.Content?.Parts?.FirstOrDefault()?.Text ?? string.Empty;
        var tknUsage = llmResp.UsageMetadata;

        return new LlmResponse(
            Model: _cfgOpts.cfgModel,
            Content: llmContent,
            InputTokens: tknUsage?.PromptTokenCount ?? 0,
            OutputTokens: tknUsage?.CandidatesTokenCount ?? 0);
    }

    private sealed record GeminiRequest(
        [property: JsonPropertyName("contents")] IReadOnlyList<GeminiContent> Contents,
        [property: JsonPropertyName("generationConfig")] GeminiGenerationConfig GenerationConfig);

    private sealed record GeminiContent(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPart> Parts);

    private sealed record GeminiPart(
        [property: JsonPropertyName("text")] string Text);

    private sealed record GeminiGenerationConfig(
        [property: JsonPropertyName("maxOutputTokens")] int MaxOutputTokens);

    private sealed record GeminiResponse(
        [property: JsonPropertyName("candidates")] IReadOnlyList<GeminiCandidate>? Candidates,
        [property: JsonPropertyName("usageMetadata")] GeminiUsage? UsageMetadata);

    private sealed record GeminiCandidate(
        [property: JsonPropertyName("content")] GeminiContent? Content);

    private sealed record GeminiUsage(
        [property: JsonPropertyName("promptTokenCount")] int PromptTokenCount,
        [property: JsonPropertyName("candidatesTokenCount")] int CandidatesTokenCount);
}
