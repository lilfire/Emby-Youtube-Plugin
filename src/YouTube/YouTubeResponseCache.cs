using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Shared API requests only. Personal metadata is stored with its owner's listing.
internal sealed class YouTubeResponseCache
{
    private readonly Func<string?> _directory;
    private readonly Func<string, CancellationToken, Task<JsonDocument?>> _fetch;

    internal YouTubeResponseCache(Func<string?> directory, Func<string, CancellationToken, Task<JsonDocument?>> fetch)
    {
        _directory = directory;
        _fetch = fetch;
    }

    // Hold onto recent API responses so we don't ask YouTube for the same
    // data more often than needed.
    private record CachedResponse(
        string Json,
        long CachedAtMs,
        long ExpiresAtMs,
        string? CacheTag);
    private record DiskCacheHit(string Json, long AgeMs);
    private readonly ConcurrentDictionary<string, CachedResponse> _responses = new();
    private readonly ConcurrentDictionary<string, SharedInFlightRequest> _inFlight = new();
    private readonly object _mutationLock = new();
    private long _cacheGeneration;
    private const int MaxCacheEntries = 200;

    // YouTube's API terms cap persisted API data at 30 days. Each call
    // gets the smaller of its own TTL and this disk limit.
    private const long DiskCacheTtlMs = 30L * 24 * 60 * 60 * 1000;
    private const string CacheKeySchemaPrefix = "youtube-api-cache-v2|";
    private const string PlaylistCacheTagPrefix = "playlist:";
    private long _lastDiskCleanupUtcTicks;
    private int _diskCleanupRunning;

    // One cancellable fetch can serve several callers. A caller may stop
    // waiting without affecting the others; the HTTP work is cancelled only
    // after the final waiter leaves. Abandoning the entry is synchronized so
    // a new waiter can never attach between the zero-waiter check and cancel.
    private sealed class SharedInFlightRequest
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Lazy<Task<string?>> _work;
        private int _waiters;
        private bool _abandoned;
        private bool _completed;

        public SharedInFlightRequest(
            Func<CancellationToken, Task<string?>> factory,
            Action<SharedInFlightRequest> onCompleted)
        {
            _work = new Lazy<Task<string?>>(
                async () =>
                {
                    try
                    {
                        return await factory(_cancellation.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_sync)
                            _completed = true;
                        try
                        {
                            onCompleted(this);
                        }
                        finally
                        {
                            _cancellation.Dispose();
                        }
                    }
                },
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public Task<string?> Work => _work.Value;

        public bool TryAddWaiter()
        {
            lock (_sync)
            {
                if (_abandoned)
                    return false;

                _waiters++;
                return true;
            }
        }

        public bool ReleaseWaiterAndAbandonIfUnused()
        {
            lock (_sync)
            {
                if (_waiters <= 0)
                    return false;

                _waiters--;
                if (_waiters != 0 || _completed || _abandoned)
                    return false;

                _abandoned = true;
                return true;
            }
        }

        public void Cancel()
        {
            try { _cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    internal async Task<JsonDocument?> ReadAsync(
        string url,
        CancellationToken ct,
        long memTtl,
        string? cacheTag = null)
    {
        ct.ThrowIfCancellationRequested();
        var diskTtl = Math.Min(memTtl, DiskCacheTtlMs);
        var now = Environment.TickCount64;

        // First stop: in-memory cache.
        if (_responses.TryGetValue(url, out var cached))
        {
            if (now < cached.ExpiresAtMs)
            {
                try { return JsonDocument.Parse(cached.Json); }
                catch (JsonException ex)
                {
                    Debug.WriteLine($"[YouTubeApi] Dropping invalid memory cache entry: {ex.Message}");
                    _responses.TryRemove(url, out _);
                }
            }
            else
            {
                _responses.TryRemove(url, out _);
            }
        }

        // Next stop: on-disk cache.
        var diskReadGeneration = Interlocked.Read(ref _cacheGeneration);
        var diskHit = TryReadDiskCache(url, diskTtl, cacheTag);
        if (diskHit != null)
        {
            // Preserve the original age. Promoting a nearly expired disk
            // entry must not grant it a brand-new full memory lifetime.
            var remainingMs = Math.Max(1, memTtl - diskHit.AgeMs);
            var promoted = false;
            lock (_mutationLock)
            {
                if (Interlocked.Read(ref _cacheGeneration) == diskReadGeneration)
                {
                    _responses[url] = new CachedResponse(
                        diskHit.Json,
                        now - diskHit.AgeMs,
                        now + remainingMs,
                        cacheTag);
                    EvictCacheIfNeeded();
                    promoted = true;
                }
            }
            if (promoted)
                return JsonDocument.Parse(diskHit.Json);
        }

        // Coalesce identical cache misses. A cancelled caller stops waiting
        // without affecting peers, while the final departing waiter cancels
        // the shared HTTP work so abandoned misses cannot occupy the gate.
        var cacheGeneration = Interlocked.Read(ref _cacheGeneration);
        var inFlightKey = GetInFlightKey(url, memTtl, cacheTag, cacheGeneration);
        SharedInFlightRequest pending;
        while (true)
        {
            pending = _inFlight.GetOrAdd(
                inFlightKey,
                _ => new SharedInFlightRequest(
                    cancellationToken => FetchAndCacheJsonAsync(
                        url,
                        memTtl,
                        cacheTag,
                        cacheGeneration,
                        cancellationToken),
                    completed => RemoveInFlightRequest(inFlightKey, completed)));
            if (pending.TryAddWaiter())
                break;

            RemoveInFlightRequest(inFlightKey, pending);
        }

        string? freshJson;
        try
        {
            freshJson = await pending.Work.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (pending.ReleaseWaiterAndAbandonIfUnused())
            {
                RemoveInFlightRequest(inFlightKey, pending);
                pending.Cancel();
            }
        }
        if (freshJson != null)
            return JsonDocument.Parse(freshJson);

        // Never mix an old page with new pages during an Emby scan.
        // Every waiter has its own scan context, even for a coalesced miss.
        if (YouTubeWatchStateScan.RejectListing()) return null;

        // If YouTube is unreachable, fall back to the freshest disk copy
        // we have. Stale content beats an empty channel during an outage
        // or after quota is blown.
        var staleReadGeneration = Interlocked.Read(ref _cacheGeneration);
        var staleHit = TryReadDiskCache(url, DiskCacheTtlMs, cacheTag);
        if (staleHit != null)
        {
            Debug.WriteLine("[YouTubeApi] API unavailable, serving stale cache");
            // A stale preview must never become a cache hit for a scan.
            if (Interlocked.Read(ref _cacheGeneration) == staleReadGeneration)
                return JsonDocument.Parse(staleHit.Json);
        }

        return null;
    }

    private static string GetInFlightKey(
        string url,
        long ttlMs,
        string? cacheTag,
        long cacheGeneration) =>
        $"{cacheGeneration}|{ttlMs}|{cacheTag ?? string.Empty}|{url}";

    private bool RemoveInFlightRequest(
        string inFlightKey,
        SharedInFlightRequest request) =>
        ((ICollection<KeyValuePair<string, SharedInFlightRequest>>)_inFlight)
        .Remove(new KeyValuePair<string, SharedInFlightRequest>(inFlightKey, request));

    private async Task<string?> FetchAndCacheJsonAsync(
        string url,
        long memTtl,
        string? cacheTag,
        long cacheGeneration,
        CancellationToken cancellationToken)
    {
        using var doc = await _fetch(url, cancellationToken).ConfigureAwait(false);
        if (doc == null)
            return null;

        var json = doc.RootElement.GetRawText();
        lock (_mutationLock)
        {
            if (Interlocked.Read(ref _cacheGeneration) == cacheGeneration)
            {
                var cachedAt = Environment.TickCount64;
                _responses[url] = new CachedResponse(
                    json,
                    cachedAt,
                    cachedAt + memTtl,
                    cacheTag);
                EvictCacheIfNeeded();
                WriteDiskCache(url, json, cacheTag);
            }
        }
        return json;
    }

    // ---- disk cache helpers ----

    private static string GetDiskCacheKey(string url)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(CacheKeySchemaPrefix + url));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string GetDiskCacheTagKey(string? cacheTag)
    {
        if (string.IsNullOrEmpty(cacheTag))
            return "general";

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(CacheKeySchemaPrefix + "tag|" + cacheTag));
        return Convert.ToHexString(bytes).ToLowerInvariant().Substring(0, 24);
    }

    private static string GetDiskCacheFile(string cacheDir, string url, string? cacheTag) =>
        Path.Combine(
            cacheDir,
            $"{GetDiskCacheTagKey(cacheTag)}-{GetDiskCacheKey(url)}.json");

    internal static string GetPlaylistCacheTag(string playlistId) =>
        PlaylistCacheTagPrefix + (playlistId ?? string.Empty).Trim();

    private DiskCacheHit? TryReadDiskCache(string url, long ttlMs, string? cacheTag)
    {
        string? file = null;
        try
        {
            var cacheDir = _directory();
            if (string.IsNullOrEmpty(cacheDir)) return null;

            MaybeRunDiskCleanup(cacheDir);
            file = GetDiskCacheFile(cacheDir, url, cacheTag);
            if (!File.Exists(file)) return null;

            var lastWrite = File.GetLastWriteTimeUtc(file);
            var ageMs = Math.Max(0, (long)(DateTime.UtcNow - lastWrite).TotalMilliseconds);
            if (ageMs > ttlMs) return null;

            var json = File.ReadAllText(file, Encoding.UTF8);
            // Validate before returning or promoting the entry. A power loss
            // must not leave a permanently unreadable cache file in the path.
            using (var parsed = JsonDocument.Parse(json))
            {
                if (parsed.RootElement.ValueKind != JsonValueKind.Object ||
                    !parsed.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    throw new JsonException("Cached YouTube response lacks an items array.");
            }
            return new DiskCacheHit(json, ageMs);
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"[YouTubeApi] Dropping corrupt disk cache entry: {ex.Message}");
            TryDeleteCacheFile(file);
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[YouTubeApi] ReadDiskCache failed: {ex.Message}");
            return null;
        }
    }

    private void WriteDiskCache(string url, string json, string? cacheTag)
    {
        string? tempFile = null;
        try
        {
            var cacheDir = _directory();
            if (string.IsNullOrEmpty(cacheDir)) return;

            Directory.CreateDirectory(cacheDir);
            var file = GetDiskCacheFile(cacheDir, url, cacheTag);
            tempFile = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tempFile, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempFile, file, overwrite: true);
            tempFile = null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[YouTubeApi] WriteDiskCache failed: {ex.Message}");
        }
        finally
        {
            TryDeleteCacheFile(tempFile);
        }
    }

    private void MaybeRunDiskCleanup(string cacheDir)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var lastTicks = Interlocked.Read(ref _lastDiskCleanupUtcTicks);
        if (lastTicks != 0 && nowTicks - lastTicks < TimeSpan.TicksPerDay)
            return;
        if (Interlocked.CompareExchange(ref _diskCleanupRunning, 1, 0) != 0)
            return;

        Interlocked.Exchange(ref _lastDiskCleanupUtcTicks, nowTicks);
        Task.Run(() =>
        {
            try
            {
                var cutoff = DateTime.UtcNow.AddMilliseconds(-DiskCacheTtlMs);
                foreach (var file in Directory.EnumerateFiles(cacheDir, "*.json"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff)
                            File.Delete(file);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[YouTubeApi] Disk cache cleanup skipped {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
                var tempCutoff = DateTime.UtcNow.AddDays(-1);
                foreach (var file in Directory.EnumerateFiles(cacheDir, "*.tmp"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < tempCutoff)
                            File.Delete(file);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[YouTubeApi] Temp cache cleanup skipped {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
                Debug.WriteLine("[YouTubeApi] Disk cache cleanup done.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[YouTubeApi] Disk cache cleanup failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _diskCleanupRunning, 0);
            }
        });
    }

    private static void TryDeleteCacheFile(string? file)
    {
        if (string.IsNullOrEmpty(file)) return;
        try
        {
            if (File.Exists(file))
                File.Delete(file);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[YouTubeApi] Cache file delete failed: {ex.Message}");
        }
    }

    private void EvictCacheIfNeeded()
    {
        if (_responses.Count <= MaxCacheEntries) return;
        var now = Environment.TickCount64;

        // First pass: drop expired entries.
        foreach (var kvp in _responses)
        {
            if (now >= kvp.Value.ExpiresAtMs)
                _responses.TryRemove(kvp.Key, out _);
        }

        // Still over the cap (everything fresh): drop the oldest by
        // CachedAtMs so memory doesn't grow forever.
        if (_responses.Count > MaxCacheEntries)
        {
            var overflow = _responses.Count - MaxCacheEntries;
            var oldest = _responses
                .OrderBy(kvp => kvp.Value.CachedAtMs)
                .Take(overflow)
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var key in oldest)
                _responses.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Clears cached responses associated with a playlist. Only a hash of
    /// the safe playlist tag is persisted in filenames; request URLs and API
    /// keys are never written as cache metadata.
    /// </summary>
    internal void InvalidateCacheContaining(string substring)
    {
        if (string.IsNullOrEmpty(substring)) return;
        try
        {
            lock (_mutationLock)
            {
                try
                {
                    var playlistTag = GetPlaylistCacheTag(substring);
                    foreach (var kvp in _responses.ToList())
                    {
                        if (string.Equals(kvp.Value.CacheTag, playlistTag, StringComparison.Ordinal)
                            || kvp.Key.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            _responses.TryRemove(kvp.Key, out _);
                            var cacheDir = _directory();
                            if (!string.IsNullOrEmpty(cacheDir))
                                TryDeleteCacheFile(GetDiskCacheFile(cacheDir, kvp.Key, kvp.Value.CacheTag));
                        }
                    }

                    var diskCacheDir = _directory();
                    if (!string.IsNullOrEmpty(diskCacheDir) && Directory.Exists(diskCacheDir))
                    {
                        var prefix = GetDiskCacheTagKey(playlistTag) + "-";
                        foreach (var file in Directory.EnumerateFiles(diskCacheDir, "*.json"))
                        {
                            if (Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
                                TryDeleteCacheFile(file);
                        }
                    }
                }
                finally
                {
                    // Advance only after deletion. A disk reader that starts
                    // while this lock is held must retain the old generation
                    // and fail its promotion check after invalidation ends.
                    Interlocked.Increment(ref _cacheGeneration);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[YouTubeApi] InvalidateCacheContaining failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Drops the in-memory response cache after settings change.
    /// Disk cache remains available for normal TTL-based reuse and stale
    /// fallback behavior.
    /// </summary>
    internal void InvalidateAllCache()
    {
        try
        {
            lock (_mutationLock)
            {
                Interlocked.Increment(ref _cacheGeneration);
                _responses.Clear();
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[YouTubeApi] InvalidateAllCache failed: {ex.Message}"); }
    }
}
