using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.YouTubePlugin
{
    public static class YouTubeApi
    {
        private const string ApiBase = "https://www.googleapis.com/youtube/v3";

        private static HashSet<string>? _supportedContentRegions;
        private static readonly YouTubeResponseCache Cache = new(() => Plugin.CachePath, TryGetJsonAsync);

        // The response cache caps disk lifetimes separately.
        private const long FreshListTtlMs = 6 * 60 * 60 * 1000;       // Trending and ordinary playlists: 6 hours.
        private const long ChannelUploadsTtlMs = 55 * 60 * 1000;    // Expires before an hourly channel refresh.
        private const long ChannelDetailsCacheTtlMs = 6 * 60 * 60 * 1000;       // Channel names and thumbnails: 6 hours.
        private const long SearchTtlMs = 24 * 60 * 60 * 1000;           // Search has a separate daily call limit.
        private const long CategoriesTtlMs = 30L * 24 * 60 * 60 * 1000; // Categories rarely change.
        // This response also contains status, live state, and statistics, so it
        // must not be kept for months like immutable metadata.
        private const long VideoDetailTtlMs = 15 * 60 * 1000;

        private static readonly HttpClient Http = new HttpClient(
            YouTubeHttpClientFactory.CreateHandler(
                allowAutoRedirect: false,
                automaticDecompression: DecompressionMethods.All))
        {
            // ResponseHeadersRead completes as soon as the headers arrive, so
            // HttpClient.Timeout would not cover a stalled response body. Each
            // attempt below has its own timeout spanning send, read, and parse.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            DefaultRequestHeaders =
            {
                { "User-Agent", "EmbyYouTubePlugin/1.0" },
                { "Accept", "application/json" }
            }
        };

        private static readonly TimeSpan[] RetryDelays = YouTubeRequestPolicy.DefaultDelays();
        private static readonly TimeSpan RequestAttemptTimeout = TimeSpan.FromSeconds(30);

        // Keep bursts gentle so YouTube is less likely to answer with 429s.
        // The gate has to be held for the whole request, not just the
        // bookkeeping below — otherwise we have no real concurrency limit.
        private static readonly SemaphoreSlim ApiGate = new(6, 6);
        private static readonly SemaphoreSlim RequestStartGate = new(1, 1);
        private static long _lastCallTicks = 0;
        private const int MinCallIntervalMs = 250;

        private static readonly Queue<long> _requestTimestamps = new();
        private static readonly object _budgetLock = new();
        // Hard local cap: 240 requests per minute. Below ~4 req/s keeps
        // refreshes polite and predictable.
        private const int MaxRequestsPerWindow = 240;
        private const int BudgetWindowMs = 60_000;

        // Acquires the gate and applies the per-call spacing rules. The caller
        // must Release the gate when the HTTP request finishes — enforced via
        // the IDisposable returned (use it with a using statement).
        internal static async Task<IDisposable> AcquireGateAsync(CancellationToken ct, bool serverKey)
        {
            await ApiGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (serverKey) await ReserveRequestStartAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                ApiGate.Release();
                throw;
            }
            return new GateLease();
        }

        private sealed class GateLease : IDisposable
        {
            private int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    ApiGate.Release();
            }
        }

        private static async Task ReserveRequestStartAsync(CancellationToken ct)
        {
            await RequestStartGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    long waitMs;
                    lock (_budgetLock)
                    {
                        var now = Environment.TickCount64;
                        while (_requestTimestamps.Count > 0
                               && (now - _requestTimestamps.Peek()) >= BudgetWindowMs)
                        {
                            _requestTimestamps.Dequeue();
                        }

                        var spacingWait = _lastCallTicks == 0
                            ? 0
                            : Math.Max(0, MinCallIntervalMs - (now - _lastCallTicks));
                        var budgetWait = _requestTimestamps.Count < MaxRequestsPerWindow
                            ? 0
                            : Math.Max(1, BudgetWindowMs - (now - _requestTimestamps.Peek()));
                        waitMs = Math.Max(spacingWait, budgetWait);

                        if (waitMs <= 0)
                        {
                            _lastCallTicks = now;
                            _requestTimestamps.Enqueue(now);
                            return;
                        }
                    }

                    Debug.WriteLine($"[YouTubeApi] Request pacing active, waiting {waitMs}ms...");
                    await Task.Delay((int)Math.Min(waitMs, int.MaxValue), ct).ConfigureAwait(false);
                }
            }
            finally
            {
                RequestStartGate.Release();
            }
        }

        private static Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
        {
            var key = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["key"]
                ?? throw new InvalidOperationException("Missing YouTube key.");
            return YouTubeRequestPolicy.ReadAsync(Http, url, key, RequestAttemptTimeout, RetryDelays,
                () => QuotaTracker.RecordCall(url), ct);
        }

        private static async Task<JsonDocument?> TryGetJsonAsync(string url, CancellationToken ct)
        {
            try
            {
                return await GetJsonAsync(url, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[YouTubeApi] TryGetJsonAsync failed: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        public static void InvalidateCacheContaining(string substring) => Cache.InvalidateCacheContaining(substring);

        public static void InvalidateAllCache() => Cache.InvalidateAllCache();

        // Channel details.

        public static async Task<(string? id, string? name, string? thumb, string? uploadsPlaylistId)>
            GetChannelDetailsAsync(string apiKey, string query, bool isHandle, CancellationToken ct)
        {
            try
            {
                // Resolving handles directly avoids a costly search.list request.
                var selector = isHandle ? "forHandle" : "id";
                var value = isHandle ? query.TrimStart('@') : query;
                var url = $"{ApiBase}/channels?part=snippet,contentDetails,brandingSettings,statistics&{selector}={Uri.EscapeDataString(value)}&key={Uri.EscapeDataString(apiKey)}";
                using var doc = await Cache.ReadAsync(url, ct, ChannelDetailsCacheTtlMs).ConfigureAwait(false);
                return ReadChannelDetails(doc, isHandle ? null : query);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[YouTubeApi] GetChannelDetailsAsync failed for '{query}': {ex.Message}");
            }
            return (null, null, null, null);
        }

        internal static (string? id, string? name, string? thumb, string? uploadsPlaylistId)
            ReadChannelDetails(JsonDocument? doc, string? requestedId)
        {
            if (doc == null || !doc.RootElement.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
                return (requestedId, null, null, null);

            var channel = items[0];
            YouTubeChannel.RememberSharedBrand(channel);
            string? uploads = null;
            if (channel.TryGetProperty("contentDetails", out var content)
                && content.TryGetProperty("relatedPlaylists", out var playlists))
                uploads = GetString(playlists, "uploads");

            return (requestedId ?? GetString(channel, "id"), GetNestedString(channel, "snippet", "title"),
                GetBestThumbnail(channel), uploads);
        }

        // Playlist details.

        public static async Task<(string? name, string? thumb, int videoCount, bool lookupSucceeded)>
            GetPlaylistDetailsAsync(string apiKey, string playlistId, CancellationToken ct)
        {
            try
            {
                var url = $"{ApiBase}/playlists?part=snippet,contentDetails&id={Uri.EscapeDataString(playlistId)}&key={Uri.EscapeDataString(apiKey)}";
                using var doc = await Cache.ReadAsync(
                        url,
                        ct,
                        ChannelDetailsCacheTtlMs,
                        YouTubeResponseCache.GetPlaylistCacheTag(playlistId))
                    .ConfigureAwait(false);
                if (doc == null) return (null, null, 0, false);

                var root = doc.RootElement;
                if (root.TryGetProperty("items", out var items)
                    && items.ValueKind == JsonValueKind.Array
                    && items.GetArrayLength() > 0)
                {
                    var pl = items[0];
                    var name = GetNestedString(pl, "snippet", "title");
                    var thumb = GetBestThumbnail(pl);
                    if (pl.TryGetProperty("contentDetails", out var cd)
                        && cd.TryGetProperty("itemCount", out var ic)
                        && ic.TryGetInt32(out var count) && count >= 0)
                        return (name, thumb, count, true);
                    YouTubeWatchStateScan.RejectListing();
                    return (null, null, 0, false);
                }

                return (null, null, 0, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[YouTubeApi] GetPlaylistDetailsAsync failed for '{playlistId}': {ex.Message}");
            }
            return (null, null, 0, false);
        }

        // search.list has its own daily call bucket. Cache each query for a full
        // day so browsing does not repeatedly spend those calls.
        public static async Task<JsonDocument?> SearchVideosAsync(
            string apiKey, string query, string? pageToken, CancellationToken ct)
        {
            var q = Uri.EscapeDataString(query ?? "");
            var url = $"{ApiBase}/search?part=snippet&q={q}&type=video&maxResults=50&key={Uri.EscapeDataString(apiKey)}";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            return await Cache.ReadAsync(url, ct, SearchTtlMs).ConfigureAwait(false);
        }

        // Channel uploads come from the uploads playlist (1 quota unit) instead
        // of search.list.

        public static async Task<JsonDocument?> GetChannelVideosAsync(
            string apiKey, string channelId, string? pageToken, CancellationToken ct,
            string sortBy = "date")
        {
            // "date" is the default and uses the cheap uploads playlist.
            // Anything else needs search.list with an order parameter.
            var normalized = (sortBy ?? "date").Trim().ToLowerInvariant() switch
            {
                "viewcount" => "viewCount",
                "rating" => "rating",
                "relevance" => "relevance",
                _ => "date"
            };
            if (normalized == "date" || string.IsNullOrEmpty(normalized))
            {
                var uploadsPlaylistId = "UU" + channelId.Substring(2);
                return await GetPlaylistVideosAsync(apiKey, uploadsPlaylistId, pageToken, ct)
                    .ConfigureAwait(false);
            }

            var url = $"{ApiBase}/search?part=snippet&channelId={Uri.EscapeDataString(channelId)}" +
                      $"&type=video&maxResults=50&order={Uri.EscapeDataString(normalized)}" +
                      $"&key={Uri.EscapeDataString(apiKey)}";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            return await Cache.ReadAsync(url, ct, SearchTtlMs, YouTubeResponseCache.GetPlaylistCacheTag(channelId)).ConfigureAwait(false);
        }

        // Playlist videos.

        public static async Task<JsonDocument?> GetPlaylistVideosAsync(
            string apiKey, string playlistId, string? pageToken, CancellationToken ct)
        {
            var url = $"{ApiBase}/playlistItems?part=snippet,contentDetails&playlistId={Uri.EscapeDataString(playlistId)}" +
                      $"&maxResults=50&key={Uri.EscapeDataString(apiKey)}";
            if (!string.IsNullOrEmpty(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            // Channel uploads must expire before an hourly refresh; ordinary
            // saved playlists retain their existing six-hour lifetime.
            return await Cache.ReadAsync(
                    url,
                    ct,
                    playlistId.StartsWith("UU", StringComparison.Ordinal) ? ChannelUploadsTtlMs : FreshListTtlMs,
                    YouTubeResponseCache.GetPlaylistCacheTag(playlistId))
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the first up-to-N video IDs from a playlist while bypassing
        /// every cache. Used by the watch-later poll so we always see the live
        /// state of the playlist, not the cached six-hour snapshot.
        /// </summary>
        public static async Task<List<string>> GetPlaylistVideoIdsFreshAsync(
            string apiKey, string playlistId, int maxItems, CancellationToken ct)
        {
            var snapshot = await GetPlaylistSnapshotFreshAsync(apiKey, playlistId, maxItems, ct)
                .ConfigureAwait(false);
            return snapshot.VideoIds;
        }

        public static async Task<(List<string> VideoIds, int TotalResults)> GetPlaylistSnapshotFreshAsync(
            string apiKey, string playlistId, int maxItems, CancellationToken ct)
        {
            if (maxItems <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxItems));

            var ids = new List<string>();
            var seenPageTokens = new HashSet<string>(StringComparer.Ordinal);
            string? pageToken = null;
            var totalResults = -1;
            // 5 pages * 50 = 250 IDs is plenty for change detection.
            for (int page = 0; page < 5 && ids.Count < maxItems; page++)
            {
                if (!seenPageTokens.Add(pageToken ?? string.Empty))
                    throw new InvalidOperationException($"Fresh playlist check returned a repeated page token for '{playlistId}'.");

                var url = $"{ApiBase}/playlistItems?part=contentDetails&playlistId={Uri.EscapeDataString(playlistId)}" +
                          $"&maxResults=50&key={Uri.EscapeDataString(apiKey)}";
                if (!string.IsNullOrEmpty(pageToken))
                    url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

                // This is a change detector. Returning a partial list after a
                // failed later page would look like a real playlist change, so
                // any request failure must propagate to the poller.
                try
                {
                    using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
                    if (!doc.RootElement.TryGetProperty("items", out var items)
                        || items.ValueKind != JsonValueKind.Array)
                    {
                        throw new JsonException("Playlist response does not contain an items array.");
                    }

                    if (page == 0)
                    {
                        if (!doc.RootElement.TryGetProperty("pageInfo", out var pageInfo)
                            || pageInfo.ValueKind != JsonValueKind.Object
                            || !pageInfo.TryGetProperty("totalResults", out var totalResultsElement)
                            || !totalResultsElement.TryGetInt32(out totalResults))
                        {
                            throw new JsonException("Playlist response does not contain pageInfo.totalResults.");
                        }
                    }

                    foreach (var item in items.EnumerateArray())
                    {
                        var vid = GetNestedString(item, "contentDetails", "videoId");
                        if (!string.IsNullOrEmpty(vid)) ids.Add(vid!);
                        if (ids.Count >= maxItems) break;
                    }

                    pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var ptEl)
                        ? ptEl.GetString()
                        : null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Fresh playlist check failed for '{playlistId}' on page {page + 1}.",
                        ex);
                }
                if (string.IsNullOrEmpty(pageToken)) break;
            }

            if (totalResults < 0)
                throw new JsonException("Playlist response did not provide a total result count.");

            return (ids, totalResults);
        }

        // Trending videos.

        public static async Task<JsonDocument?> GetTrendingAsync(
            string apiKey, string? regionCode, string? categoryId, CancellationToken ct)
        {
            regionCode = await ResolveContentRegionAsync(apiKey, regionCode, fallback: null, ct)
                .ConfigureAwait(false);
            var url = $"{ApiBase}/videos?part=snippet,contentDetails,statistics" +
                      $"&chart=mostPopular&maxResults=50&key={Uri.EscapeDataString(apiKey)}";
            if (!string.IsNullOrEmpty(regionCode))
                url += $"&regionCode={Uri.EscapeDataString(regionCode)}";
            if (!string.IsNullOrEmpty(categoryId) && categoryId != "0")
                url += $"&videoCategoryId={Uri.EscapeDataString(categoryId)}";
            // Trending shifts often, but a 6h cache keeps quota usage calm.
            return await Cache.ReadAsync(url, ct, FreshListTtlMs).ConfigureAwait(false);
        }

        // Video categories for the Categories browser.

        public static async Task<JsonDocument?> GetVideoCategoriesAsync(
            string apiKey, string regionCode, CancellationToken ct)
        {
            regionCode = await ResolveContentRegionAsync(apiKey, regionCode, fallback: "US", ct)
                .ConfigureAwait(false) ?? "US";
            var url = $"{ApiBase}/videoCategories?part=snippet&regionCode={Uri.EscapeDataString(regionCode)}" +
                      $"&key={Uri.EscapeDataString(apiKey)}";
            // Categories almost never change, so we keep them for the full
            // disk window.
            return await Cache.ReadAsync(url, ct, CategoriesTtlMs).ConfigureAwait(false);
        }

        public static async Task<JsonDocument?> GetI18nRegionsAsync(
            string apiKey,
            CancellationToken ct)
        {
            var url = $"{ApiBase}/i18nRegions?part=snippet&hl=en_US&key={Uri.EscapeDataString(apiKey)}";
            var doc = await Cache.ReadAsync(url, ct, CategoriesTtlMs).ConfigureAwait(false);
            if (doc == null)
                return null;

            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("items", out var items)
                && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var code = GetString(item, "id")
                               ?? GetNestedString(item, "snippet", "gl");
                    if (code is { Length: 2 }
                        && code.All(character =>
                            character is >= 'A' and <= 'Z'
                            || character is >= 'a' and <= 'z'))
                        codes.Add(code.ToUpperInvariant());
                }
            }

            if (codes.Count > 0)
                Volatile.Write(ref _supportedContentRegions, codes);
            return doc;
        }

        internal static async Task<string?> ResolveContentRegionAsync(
            string apiKey,
            string? regionCode,
            string? fallback,
            CancellationToken ct)
        {
            var normalized = (regionCode ?? string.Empty).Trim().ToUpperInvariant();
            if (normalized.Length == 0)
                return fallback;

            var supported = Volatile.Read(ref _supportedContentRegions);
            if (supported == null)
            {
                using var regionDocument = await GetI18nRegionsAsync(apiKey, ct).ConfigureAwait(false);
                supported = Volatile.Read(ref _supportedContentRegions);
            }

            // If the validation endpoint itself is temporarily unavailable,
            // preserve the saved value; the normal request can still use a
            // previously valid region. Once validation succeeds, unsupported
            // values deterministically fall back instead of producing empty
            // Trending/Categories folders.
            return supported == null || supported.Contains(normalized)
                ? normalized
                : fallback;
        }

        // Batch video details, up to 50 IDs per request.

        public static async Task<JsonDocument?> GetVideoDetailsBatchAsync(
            string apiKey, IEnumerable<string> videoIds, CancellationToken ct)
        {
            var ids = string.Join(",", videoIds);
            // The status part lets us drop private, rejected and
            // non-embeddable videos before they show up as broken items.
            var url = $"{ApiBase}/videos?part=snippet,contentDetails,statistics,liveStreamingDetails,status" +
                      $"&id={Uri.EscapeDataString(ids)}&key={Uri.EscapeDataString(apiKey)}";
            // Availability, live state, and statistics can change quickly.
            return await Cache.ReadAsync(url, ct, VideoDetailTtlMs).ConfigureAwait(false);
        }

        // Helper methods.

        public static string? GetString(JsonElement el, string name)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            if (!el.TryGetProperty(name, out var p)) return null;
            return p.ValueKind == JsonValueKind.String ? p.GetString() : p.ToString();
        }

        public static string? GetNestedString(JsonElement el, string parent, string child)
        {
            if (el.TryGetProperty(parent, out var p) && p.ValueKind == JsonValueKind.Object)
                return GetString(p, child);
            return null;
        }

        public static string? GetBestThumbnail(JsonElement el)
        {
            if (!el.TryGetProperty("snippet", out var snippet)) return null;
            if (!snippet.TryGetProperty("thumbnails", out var thumbs)) return null;
            if (thumbs.ValueKind != JsonValueKind.Object) return null;

            // Pick the sharpest thumbnail YouTube hands us.
            foreach (var quality in new[] { "maxres", "high", "medium", "default" })
            {
                if (thumbs.TryGetProperty(quality, out var t))
                {
                    var url = GetString(t, "url");
                    if (!string.IsNullOrEmpty(url)) return url;
                }
            }
            return null;
        }

        public static string GetStableVideoThumbnailUrl(string videoId, string? preferredUrl)
        {
            // mqdefault.jpg is the safest direct thumbnail URL. Larger
            // variants 404 a lot for fresh uploads, upcoming streams or
            // older videos.
            if (string.IsNullOrWhiteSpace(videoId))
                return preferredUrl ?? string.Empty;
            return $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";
        }

        /// <summary>
        /// Parses a YouTube ISO 8601 duration, such as PT1H2M3S.
        /// </summary>
        public static TimeSpan? ParseDuration(string? duration)
        {
            if (string.IsNullOrEmpty(duration)) return null;
            try
            {
                return System.Xml.XmlConvert.ToTimeSpan(duration);
            }
            catch (FormatException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[YouTubeApi] ParseDuration failed for '{duration}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Parses YouTube's publishedAt timestamp.
        /// </summary>
        public static DateTime? ParsePublishedAt(string? publishedAt)
        {
            if (string.IsNullOrEmpty(publishedAt)) return null;
            if (DateTime.TryParse(publishedAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out var dt))
                return dt;
            return null;
        }
    }
}
