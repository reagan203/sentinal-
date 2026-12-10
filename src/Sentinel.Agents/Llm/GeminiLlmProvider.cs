using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

/// <summary>ILlmProvider backed by the Google Gemini REST API (AI-01).</summary>
public sealed class GeminiLlmProvider : ILlmProvider
{
    private readonly HttpClient _http;
    private readonly GeminiOptions _options;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public GeminiLlmProvider(HttpClient http, IOptions<GeminiOptions> options)
    {
        _http = http;
        _options = options.Value;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{_options.Model}:generateContent?key={_options.ApiKey}";

        var body = new GeminiRequest(
            Contents: [new GeminiContent("user", [new GeminiPart(request.Prompt)])],
            GenerationConfig: new GeminiGenerationConfig(_options.MaxOutputTokens));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        var response = await _http.PostAsJsonAsync(url, body, JsonOpts, cts.Token);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<GeminiResponse>(JsonOpts, cts.Token)
            ?? throw new InvalidOperationException("Empty response from Gemini API");

        var candidate = result.Candidates?.FirstOrDefault()
            ?? throw new InvalidOperationException("No candidates in Gemini response");

        var text = candidate.Content?.Parts?.FirstOrDefault()?.Text ?? string.Empty;
        var usage = result.UsageMetadata;

        return new LlmResponse(
            Model: _options.Model,
            Content: text,
            InputTokens: usage?.PromptTokenCount ?? 0,
            OutputTokens: usage?.CandidatesTokenCount ?? 0);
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
