using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sentinel.Contracts;

namespace Sentinel.Agents.Llm;

public abstract partial class HttpLlmProvider<TOpts> : ILlmProvider where TOpts : LlmHttpOptions
{
    protected static readonly JsonSerializerOptions _jsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan _llmMaxRetryDelay = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;
    private readonly ILogger _llmLogger;

    protected HttpLlmProvider(HttpClient httpClient, TOpts cfgOpts, ILogger llmLogger)
    {
        _httpClient = httpClient;
        _cfgOpts = cfgOpts;
        _llmLogger = llmLogger;
    }

    protected TOpts _cfgOpts { get; }

    protected abstract string Vendor { get; }

    protected abstract HttpRequestMessage BuildRequest(LlmRequest llmReq);

    protected abstract Task<LlmResponse> ParseAsync(HttpContent httpBody, CancellationToken ct);

    public async Task<LlmResponse> CompleteAsync(LlmRequest llmReq, CancellationToken ct)
    {
        for (var llmAttempt = 1; ; llmAttempt++)
        {
            using var ctsTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ctsTimeout.CancelAfter(TimeSpan.FromSeconds(_cfgOpts.cfgTimeoutSecs));

            HttpResponseMessage httpResp;
            try
            {
                using var httpReq = BuildRequest(llmReq);
                httpResp = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, ctsTimeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (llmAttempt < _cfgOpts.cfgMaxAttempts)
                {
                    LogRetry(_llmLogger, Vendor, llmReq.Agent, llmAttempt, "timeout");
                    await Task.Delay(Backoff(llmAttempt, null), ct);
                    continue;
                }

                throw new TimeoutException($"{Vendor} did not answer within {_cfgOpts.cfgTimeoutSecs} s ({llmAttempt} attempt(s))");
            }
            catch (HttpRequestException ex) when (llmAttempt < _cfgOpts.cfgMaxAttempts)
            {
                LogRetry(_llmLogger, Vendor, llmReq.Agent, llmAttempt, ex.Message);
                await Task.Delay(Backoff(llmAttempt, null), ct);
                continue;
            }

            using (httpResp)
            {
                if (IsTransient(httpResp.StatusCode) && llmAttempt < _cfgOpts.cfgMaxAttempts)
                {
                    LogRetry(_llmLogger, Vendor, llmReq.Agent, llmAttempt, ((int)httpResp.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    await Task.Delay(Backoff(llmAttempt, httpResp.Headers.RetryAfter), ct);
                    continue;
                }

                if (!httpResp.IsSuccessStatusCode)
                    throw new HttpRequestException($"{Vendor} returned {(int)httpResp.StatusCode} {httpResp.ReasonPhrase}", null, httpResp.StatusCode);

                try
                {
                    return await ParseAsync(httpResp.Content, ctsTimeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"{Vendor} response body did not arrive within {_cfgOpts.cfgTimeoutSecs} s");
                }
            }
        }
    }

    protected static string RequireText(string? llmContent, string llmVendor, string? llmFinish) =>
        string.IsNullOrWhiteSpace(llmContent)
            ? throw new InvalidOperationException($"{llmVendor} returned an empty answer (finish reason {llmFinish ?? "unknown"})")
            : llmContent;

    private TimeSpan Backoff(int llmAttempt, RetryConditionHeaderValue? llmRetryAfter)
    {
        var llmHinted = llmRetryAfter?.Delta ?? (llmRetryAfter?.Date is { } d ? d - DateTimeOffset.UtcNow : (TimeSpan?)null);
        var llmDelay = llmHinted ?? TimeSpan.FromMilliseconds(_cfgOpts.cfgRetryBaseMs * Math.Pow(2, llmAttempt - 1));
        return llmDelay < TimeSpan.Zero ? TimeSpan.Zero : llmDelay > _llmMaxRetryDelay ? _llmMaxRetryDelay : llmDelay;
    }

    private static bool IsTransient(HttpStatusCode httpStatus) =>
        httpStatus is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout || (int)httpStatus == 529;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Vendor} call for {Agent} failed on attempt {Attempt} ({Reason}); retrying")]
    private static partial void LogRetry(ILogger logger, string vendor, string agent, int attempt, string reason);
}
