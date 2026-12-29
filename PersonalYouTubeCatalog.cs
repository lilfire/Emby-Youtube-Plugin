using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Emby.YouTubePlugin;

// Private metadata input. Check the profile generation before publishing.
internal sealed partial class PersonalYouTubeCatalog
{
    internal sealed record Video(string Id, string Title, string Description);
    internal sealed record Page(Guid OwnerUserId, Guid CollectionId, Guid GenerationId,
        long Revision, long KeyRevision, string ChannelId, Video[] Videos, string? NextPageToken)
    {
        internal string? Name { get; init; }
        internal string? Thumbnail { get; init; }
    }
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    // Shared by all owners so that many simultaneous jobs stay bounded.
    private static readonly SemaphoreSlim Requests = new(8, 8);
    // Covers headers and the complete body of one attempt.
    internal TimeSpan RequestLimit { get; set; } = TimeSpan.FromSeconds(30);
    internal TimeSpan[] RetryDelays { get; set; } = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4) };
    private readonly PersonalYouTubeStore _store;
    private readonly HttpClient _client;
    // Resolve the current administrator setting at request time. Keep the
    // shared key out of profile snapshots, job state and public responses.
    internal Func<string?> ServerApiKey { private get; init; } = static () => null;
    internal bool HasServerApiKey => !string.IsNullOrWhiteSpace(ServerApiKey());
    internal PersonalYouTubeCatalog(PersonalYouTubeStore store, HttpClient? client = null)
    { _store = store; _client = client ?? Client; }

    internal async Task<Page> ReadPageAsync(PersonalYouTubeStore.Prepared snapshot,
        string channelId, string? pageToken, CancellationToken cancellationToken)
    {
        // A copied snapshot cannot introduce a different key or channel list.
        var current = _store.Prepare(snapshot.OwnerUserId);
        if (!_store.IsCurrent(snapshot) || current.ApiKey != snapshot.ApiKey
            || !current.Channels.SequenceEqual(snapshot.Channels, StringComparer.Ordinal)
            || !current.Channels.Contains(channelId, StringComparer.Ordinal))
            throw new InvalidOperationException("Personal YouTube profile changed or channel unavailable.");
        if (current.ApiKey == null && !HasServerApiKey)
            throw new InvalidOperationException("YouTube API key required.");
        if (pageToken != null && !ValidToken(pageToken))
            throw new ArgumentException("Invalid YouTube page token.");

        // The shared credential does not change the owner's channel list or cache.
        using var channel = await ReadAsync("channels?part=contentDetails,snippet&id="
            + Uri.EscapeDataString(channelId), current, cancellationToken).ConfigureAwait(false);
        var items = channel.RootElement.GetProperty("items");
        if (items.GetArrayLength() != 1 || items[0].GetProperty("id").GetString() != channelId)
            throw new InvalidDataException("YouTube channel unavailable.");
        var uploads = items[0].GetProperty("contentDetails").GetProperty("relatedPlaylists")
            .GetProperty("uploads").GetString();
        if (uploads == null || !Regex.IsMatch(uploads, @"\AUU[A-Za-z0-9_-]{22}\z"))
            throw new InvalidDataException("Invalid YouTube uploads playlist.");
        var query = "playlistItems?part=snippet,contentDetails,status&maxResults=50&playlistId="
            + Uri.EscapeDataString(uploads);
        if (pageToken != null) query += "&pageToken=" + Uri.EscapeDataString(pageToken);
        using var videos = await ReadAsync(query, current, cancellationToken).ConfigureAwait(false);
        var result = new List<Video>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in videos.RootElement.GetProperty("items").EnumerateArray())
        {
            var id = item.GetProperty("contentDetails").GetProperty("videoId").GetString();
            var snippet = item.GetProperty("snippet");
            if (id == null || !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z")
                || snippet.GetProperty("channelId").GetString() != channelId)
                throw new InvalidDataException("Invalid YouTube uploads item.");
            // Deleted and private entries stay in the playlist without media.
            if (item.TryGetProperty("status", out var status) && status.TryGetProperty("privacyStatus", out var privacy)
                && privacy.GetString() is not ("public" or "unlisted")) continue;
            // One video has one description per page: the first, newest entry.
            if (!seen.Add(id)) continue;
            result.Add(new(id, snippet.GetProperty("title").GetString() ?? "",
                snippet.GetProperty("description").GetString() ?? ""));
        }
        var next = videos.RootElement.TryGetProperty("nextPageToken", out var token) ? token.GetString() : null;
        if (next != null && !ValidToken(next)) throw new InvalidDataException("Invalid YouTube page token.");
        if (!_store.IsCurrent(current))
            throw new InvalidOperationException("Personal YouTube profile changed during retrieval.");
        return new(current.OwnerUserId, current.CollectionId, current.GenerationId, current.Revision,
            current.KeyRevision, channelId, result.ToArray(), next) {
            Name = YouTubeApi.GetNestedString(items[0], "snippet", "title"),
            Thumbnail = YouTubeApi.GetBestThumbnail(items[0])
        };
    }

    private static bool ValidToken(string token) => token.Length is > 0 and <= 2048 && !token.Any(char.IsControl);

    private sealed class Transient : Exception
    { internal string Code { get; } internal Transient(string code) => Code = code; }

    private async Task<JsonDocument> ReadAsync(string query, PersonalYouTubeStore.Prepared snapshot,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (!_store.IsCurrent(snapshot)) throw new InvalidOperationException("Personal YouTube profile changed.");
            await Requests.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_store.IsCurrent(snapshot)) throw new InvalidOperationException("Personal YouTube profile changed.");
                // A rejected personal key must never charge the server quota.
                var key = snapshot.ApiKey ?? ServerApiKey()?.Trim();
                if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("YouTube API key required.");
                if (snapshot.ApiKey == null && ReferenceEquals(_client, Client))
                    QuotaTracker.RecordCall("/" + query.Split('?')[0] + "?");
                return await ReadOnceAsync(query, key, cancellationToken).ConfigureAwait(false);
            }
            catch (Transient failure) when (attempt >= RetryDelays.Length) { throw new PersonalYouTubeJobFailure(failure.Code); }
            catch (Transient) { }
            finally { Requests.Release(); }
            await Task.Delay(RetryDelays[attempt] * (1 + Random.Shared.NextDouble() / 4), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<JsonDocument> ReadOnceAsync(string query, string key,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(RequestLimit);
        try
        {
            using var response = await _client.GetAsync("https://www.googleapis.com/youtube/v3/" + query
                + "&key=" + Uri.EscapeDataString(key), HttpCompletionOption.ResponseHeadersRead,
                limit.Token).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var bytes = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(bytes.AsMemory(), limit.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > 4 * 1024 * 1024)
                    throw new InvalidDataException("Personal YouTube response too large.");
                buffer.Write(bytes, 0, count);
            }
            if (!response.IsSuccessStatusCode) throw Failure((int)response.StatusCode, buffer.ToArray());
            return JsonDocument.Parse(buffer.ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        // HTTP exceptions can contain the request URL and its API key.
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException and not PersonalYouTubeJobFailure)
        { throw new Transient("YouTubeUnavailable"); }
        catch (JsonException) { throw new PersonalYouTubeJobFailure("YouTubeRequestFailed"); }
    }

    // Extract only known machine-readable reasons; provider messages
    // and request URLs can contain personal credentials.
    private static Exception Failure(int status, byte[] body)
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
        // The daily project quota cannot recover within a retry; short rate limits can.
        if (reasons.Any(reason => reason is "quotaExceeded" or "dailyLimitExceeded" or "QUOTA_EXCEEDED"))
            return new PersonalYouTubeJobFailure("YouTubeQuotaExceeded");
        if (reasons.Any(reason => reason is "rateLimitExceeded" or "userRateLimitExceeded" or "RATE_LIMIT_EXCEEDED"))
            return new Transient("YouTubeQuotaExceeded");
        if (reasons.Any(reason => reason is "keyInvalid" or "accessNotConfigured" or "ipRefererBlocked" or "forbidden"
            or "API_KEY_INVALID" or "API_KEY_SERVICE_BLOCKED" or "API_KEY_IP_ADDRESS_BLOCKED" or "API_KEY_HTTP_REFERRER_BLOCKED" or "SERVICE_DISABLED"))
            return new PersonalYouTubeJobFailure("YouTubeKeyRejected");
        return status == 429 || status >= 500 ? new Transient("YouTubeUnavailable") : new PersonalYouTubeJobFailure("YouTubeRequestFailed");
    }
}
