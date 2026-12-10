using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public sealed partial class GeminiLlmProvider : ILlmProvider
{
    private const string llmApiKeyHeader = "x-goog-api-key";
    private static readonly TimeSpan _llmMaxRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions _jsonOpts = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _cfgOpts;
    private readonly ILogger<GeminiLlmProvider> _llmLogger;

    public GeminiLlmProvider(HttpClient httpClient, IOptions<GeminiOptions> cfgOpts, ILogger<GeminiLlmProvider> llmLogger)
    {
        _httpClient = httpClient;
        _cfgOpts = cfgOpts.Value;
        _llmLogger = llmLogger;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        var llmUri = new Uri(new Uri(_cfgOpts.cfgEndpoint.EndsWith('/') ? _cfgOpts.cfgEndpoint : _cfgOpts.cfgEndpoint + "/"), $"models/{Uri.EscapeDataString(_cfgOpts.cfgModel)}:generateContent");
        var llmBody = new GeminiRequest(
            Contents: [new GeminiContent("user", [new GeminiPart(llmReq.Prompt)])],
            GenerationConfig: new GeminiGenerationConfig(_cfgOpts.cfgMaxTkn, _cfgOpts.cfgTemperature, "application/json"));

        for (var llmAttempt = 1; ; llmAttempt++)
        {
            using var ctsTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ctsTimeout.CancelAfter(TimeSpan.FromSeconds(_cfgOpts.cfgTimeoutSecs));

            HttpResponseMessage httpResp;
            try
            {
                using var httpReq = new HttpRequestMessage(HttpMethod.Post, llmUri) { Content = JsonContent.Create(llmBody, options: _jsonOpts) };
                httpReq.Headers.Add(llmApiKeyHeader, _cfgOpts.cfgApiKey);
                httpResp = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, ctsTimeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (llmAttempt < _cfgOpts.cfgMaxAttempts)
                {
                    LogRetry(_llmLogger, llmReq.Agent, llmAttempt, "timeout");
                    await Task.Delay(Backoff(llmAttempt, null), ct);
                    continue;
                }

                throw new TimeoutException($"Gemini did not answer within {_cfgOpts.cfgTimeoutSecs} s ({llmAttempt} attempt(s))");
            }
            catch (HttpRequestException ex) when (llmAttempt < _cfgOpts.cfgMaxAttempts)
            {
                LogRetry(_llmLogger, llmReq.Agent, llmAttempt, ex.Message);
                await Task.Delay(Backoff(llmAttempt, null), ct);
                continue;
            }

            using (httpResp)
            {
                if (IsTransient(httpResp.StatusCode) && llmAttempt < _cfgOpts.cfgMaxAttempts)
                {
                    LogRetry(_llmLogger, llmReq.Agent, llmAttempt, ((int)httpResp.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    await Task.Delay(Backoff(llmAttempt, httpResp.Headers.RetryAfter), ct);
                    continue;
                }

                if (!httpResp.IsSuccessStatusCode)
                    throw new HttpRequestException($"Gemini returned {(int)httpResp.StatusCode} {httpResp.ReasonPhrase}", null, httpResp.StatusCode);

                GeminiResponse? llmResp;
                try
                {
                    llmResp = await httpResp.Content.ReadFromJsonAsync<GeminiResponse>(_jsonOpts, ctsTimeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"Gemini response body did not arrive within {_cfgOpts.cfgTimeoutSecs} s");
                }

                return ToLlmResponse(llmResp);
            }
        }
    }

    private LlmResponse ToLlmResponse(GeminiResponse? llmResp)
    {
        var llmCandidate = llmResp?.Candidates?.FirstOrDefault()
            ?? throw new InvalidOperationException($"Gemini returned no candidates{BlockReason(llmResp)}");

        var llmContent = string.Concat(llmCandidate.Content?.Parts?.Select(p => p.Text) ?? []);
        if (string.IsNullOrWhiteSpace(llmContent))
            throw new InvalidOperationException($"Gemini returned an empty answer (finishReason {llmCandidate.FinishReason ?? "unknown"})");

        return new LlmResponse(
            Model: _cfgOpts.cfgModel,
            Content: llmContent,
            InputTokens: llmResp!.UsageMetadata?.PromptTokenCount ?? 0,
            OutputTokens: llmResp.UsageMetadata?.CandidatesTokenCount ?? 0);
    }

    private TimeSpan Backoff(int llmAttempt, System.Net.Http.Headers.RetryConditionHeaderValue? llmRetryAfter)
    {
        var llmHinted = llmRetryAfter?.Delta ?? (llmRetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : (TimeSpan?)null);
        var llmDelay = llmHinted ?? TimeSpan.FromMilliseconds(_cfgOpts.cfgRetryBaseMs * Math.Pow(2, llmAttempt - 1));
        return llmDelay < TimeSpan.Zero ? TimeSpan.Zero : llmDelay > _llmMaxRetryDelay ? _llmMaxRetryDelay : llmDelay;
    }

    private static bool IsTransient(HttpStatusCode httpStatus) =>
        httpStatus is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static string BlockReason(GeminiResponse? llmResp) =>
        llmResp?.PromptFeedback?.BlockReason is { } r ? $" (prompt blocked: {r})" : string.Empty;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Gemini call for {Agent} failed on attempt {Attempt} ({Reason}); retrying")]
    private static partial void LogRetry(ILogger logger, string agent, int attempt, string reason);

    private sealed record GeminiRequest(
        [property: JsonPropertyName("contents")] IReadOnlyList<GeminiContent> Contents,
        [property: JsonPropertyName("generationConfig")] GeminiGenerationConfig GenerationConfig);

    private sealed record GeminiContent(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPart>? Parts);

    private sealed record GeminiPart(
        [property: JsonPropertyName("text")] string? Text);

    private sealed record GeminiGenerationConfig(
        [property: JsonPropertyName("maxOutputTokens")] int MaxOutputTokens,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("responseMimeType")] string ResponseMimeType);

    private sealed record GeminiResponse(
        [property: JsonPropertyName("candidates")] IReadOnlyList<GeminiCandidate>? Candidates,
        [property: JsonPropertyName("usageMetadata")] GeminiUsage? UsageMetadata,
        [property: JsonPropertyName("promptFeedback")] GeminiPromptFeedback? PromptFeedback);

    private sealed record GeminiCandidate(
        [property: JsonPropertyName("content")] GeminiContent? Content,
        [property: JsonPropertyName("finishReason")] string? FinishReason);

    private sealed record GeminiPromptFeedback(
        [property: JsonPropertyName("blockReason")] string? BlockReason);

    private sealed record GeminiUsage(
        [property: JsonPropertyName("promptTokenCount")] int PromptTokenCount,
        [property: JsonPropertyName("candidatesTokenCount")] int CandidatesTokenCount);
}
