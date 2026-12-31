using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// The same credential can serve both public and owner-scoped requests. Keep
// only a digest and the cooldown in memory. Never share responses or URLs.
internal static class YouTubeRequestPolicy
{
    private sealed class State
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int Users;
        internal volatile Failure? Exhausted;
        internal DateTimeOffset Until;
        internal DateTimeOffset SearchReset;
        internal DateTimeOffset OtherReset;
    }

    private sealed record Failure(string Code, bool Retry = false, bool Daily = false);
    private static readonly Dictionary<string, State> States = new();
    internal static TimeSpan[] DefaultDelays() => new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4) };

    internal static async Task<JsonDocument> ReadAsync(HttpClient client, string url, string key,
        TimeSpan timeout, TimeSpan[] delays, Action beforeSend, CancellationToken token, bool serverKey = true, string? bearer = null)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var search = url.Contains("/search?", StringComparison.Ordinal);
        State state;
        lock (States)
        {
            if (!States.TryGetValue(id, out state!)) States[id] = state = new();
            state.Users++;
        }
        var observed = state.Exhausted;
        var entered = false;
        try
        {
            // Serialize the first attempt and retries for one key. A burst of
            // waiters must see a quota response before sending another call.
            await state.Gate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            if (state.Exhausted is { } exhausted && !ReferenceEquals(observed, exhausted))
                throw new PersonalYouTubeJobFailure(exhausted.Code);
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if ((search ? state.SearchReset : state.OtherReset) > DateTimeOffset.UtcNow)
                    throw new PersonalYouTubeJobFailure("YouTubeQuotaExceeded");
                while (state.Until > DateTimeOffset.UtcNow)
                {
                    var wait = state.Until - DateTimeOffset.UtcNow;
                    if (wait <= TimeSpan.Zero) break;
                    // Honor even a long Retry-After without parking jobs for hours.
                    if (wait > TimeSpan.FromMinutes(1)) throw new PersonalYouTubeJobFailure("YouTubeUnavailable");
                    await Task.Delay(wait + TimeSpan.FromMilliseconds(1), token).ConfigureAwait(false);
                }

                JsonDocument? document;
                Failure? error;
                DateTimeOffset? retryAt;
                using (await YouTubeApi.AcquireGateAsync(token, serverKey).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    beforeSend();
                    (document, error, retryAt) = await AttemptAsync(client, url, timeout, token, bearer).ConfigureAwait(false);
                }
                if (document != null) return document;
                var failure = error!;
                if (failure.Daily)
                {
                    var reset = QuotaTracker.NextResetUtc();
                    if (search) state.SearchReset = reset;
                    else state.OtherReset = reset;
                }
                if (retryAt > state.Until) state.Until = retryAt.Value;
                if (!failure.Retry) throw new PersonalYouTubeJobFailure(failure.Code);
                if (attempt >= delays.Length)
                {
                    // The callers already queued behind these attempts share
                    // their outcome. A subsequent scan can try again.
                    state.Exhausted = failure;
                    throw new PersonalYouTubeJobFailure(failure.Code);
                }
                if (retryAt == null || retryAt <= DateTimeOffset.UtcNow)
                    state.Until = DateTimeOffset.UtcNow + delays[attempt] * (1 + Random.Shared.NextDouble() / 4);
            }
        }
        finally
        {
            if (entered) state.Gate.Release();
            lock (States)
            {
                state.Users--;
                var now = DateTimeOffset.UtcNow;
                foreach (var pair in States)
                {
                    var idle = pair.Value;
                    if (idle.Users == 0 && idle.Until <= now && idle.SearchReset <= now && idle.OtherReset <= now)
                        States.Remove(pair.Key);
                }
            }
        }
    }

    private static async Task<(JsonDocument? Document, Failure? Error, DateTimeOffset? RetryAt)> AttemptAsync(
        HttpClient client, string url, TimeSpan timeout, CancellationToken token, string? bearer)
    {
        Failure failure;
        DateTimeOffset? retryAt = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (bearer != null) request.Headers.Authorization = new("Bearer", bearer);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                limit.Token).ConfigureAwait(false);
            var header = response.Headers.RetryAfter;
            if (header?.Delta is { } delta)
            {
                var now = DateTimeOffset.UtcNow;
                retryAt = delta >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delta;
            }
            else retryAt = header?.Date;
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var bytes = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(bytes.AsMemory(), limit.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > 4 * 1024 * 1024)
                    throw new PersonalYouTubeJobFailure("YouTubeRequestFailed");
                buffer.Write(bytes, 0, count);
            }
            if (response.IsSuccessStatusCode)
            {
                var doc = JsonDocument.Parse(buffer.ToArray());
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    return (doc, null, null);
                doc.Dispose();
                throw new PersonalYouTubeJobFailure("YouTubeRequestFailed");
            }
            failure = Classify((int)response.StatusCode, buffer.ToArray());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { throw new OperationCanceledException(token); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException and not PersonalYouTubeJobFailure)
        { failure = new("YouTubeUnavailable", Retry: true); }
        catch (JsonException) { failure = new("YouTubeRequestFailed"); }

        return (null, failure, retryAt);
    }

    // Extract only known machine-readable reasons; provider messages
    // and request URLs can contain personal credentials.
    private static Failure Classify(int status, byte[] body)
    {
        var reasons = new List<string?>();
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object)
                foreach (var name in new[] { "errors", "details" })
                    if (error.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array)
                        reasons.AddRange(values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object)
                            .Select(value => value.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null));
        }
        catch (JsonException) { }
        if (reasons.Any(reason => reason is "quotaExceeded" or "dailyLimitExceeded" or "QUOTA_EXCEEDED"))
            return new("YouTubeQuotaExceeded", Daily: true);
        if (reasons.Any(reason => reason is "rateLimitExceeded" or "userRateLimitExceeded" or "RATE_LIMIT_EXCEEDED"))
            return new("YouTubeQuotaExceeded", Retry: true);
        if (reasons.Any(reason => reason is "keyInvalid" or "accessNotConfigured" or "ipRefererBlocked" or "forbidden"
            or "API_KEY_INVALID" or "API_KEY_SERVICE_BLOCKED" or "API_KEY_IP_ADDRESS_BLOCKED" or "API_KEY_HTTP_REFERRER_BLOCKED" or "SERVICE_DISABLED"))
            return new("YouTubeKeyRejected");
        return status is 408 or 429 or >= 500 ? new("YouTubeUnavailable", Retry: true) : new("YouTubeRequestFailed");
    }
}
