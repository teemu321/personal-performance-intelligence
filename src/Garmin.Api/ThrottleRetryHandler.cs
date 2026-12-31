using System.Diagnostics;
using System.Net;

namespace Garmin.Api;

/// <summary>
/// Global throttle plus retry with exponential backoff and jitter on 5xx and network errors.
/// HTTP 429 is never retried: it stops the run.
/// </summary>
public sealed class ThrottleRetryHandler(GarminApiOptions options, RequestStats stats, HttpMessageHandler inner)
    : DelegatingHandler(inner)
{
    internal static readonly HttpRequestOptionsKey<TimeSpan> LatencyKey = new("latency");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _interval = TimeSpan.FromSeconds(1 / options.RequestsPerSecond);
    private long? _lastStart;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await WaitForTurnAsync(ct);
            var isLastAttempt = attempt >= options.MaxAttempts;
            var startedAt = Stopwatch.GetTimestamp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.AttemptTimeout);
            try
            {
                var response = await base.SendAsync(request, timeout.Token);
                await response.Content.LoadIntoBufferAsync(timeout.Token);
                request.Options.Set(LatencyKey, Stopwatch.GetElapsedTime(startedAt));
                stats.RecordStatus((int)response.StatusCode);

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    stats.RetryAfter = response.Headers.RetryAfter?.ToString();
                    response.Dispose();
                    throw new GarminRateLimitException(stats.RetryAfter);
                }
                if ((int)response.StatusCode < 500 || isLastAttempt)
                {
                    return response;
                }
                response.Dispose();
            }
            catch (Exception ex) when (IsNetworkError(ex, ct))
            {
                stats.RecordNetworkError();
                if (isLastAttempt)
                {
                    var cause = ex is OperationCanceledException
                        ? new TimeoutException($"No complete response within the configured timeout of {options.AttemptTimeout.TotalSeconds} s per attempt.", ex)
                        : ex;
                    throw new HttpRequestException($"All {options.MaxAttempts} attempts failed. The last error follows.", cause);
                }
            }
            var backoff = options.InitialBackoff * Math.Pow(2, attempt - 1);
            await Task.Delay(backoff * (0.5 + Random.Shared.NextDouble()), ct);
        }
    }

    private static bool IsNetworkError(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException
        || (ex is OperationCanceledException && ct.IsCancellationRequested == false);

    private async Task WaitForTurnAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_lastStart is long last)
            {
                var wait = _interval - Stopwatch.GetElapsedTime(last);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct);
                }
            }
            _lastStart = Stopwatch.GetTimestamp();
        }
        finally
        {
            _gate.Release();
        }
    }
}
