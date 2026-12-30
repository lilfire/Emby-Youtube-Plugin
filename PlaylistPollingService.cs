using System.Globalization;
using System.Text.Json;

namespace Emby.YouTubePlugin
{
    internal sealed class PlaylistPollingService
    {
        private readonly Dictionary<string, string> _lastPlaylistFingerprints = new(StringComparer.Ordinal);
        private readonly object _playlistFingerprintLock = new();
        private static readonly object PlaylistFingerprintFileLock = new();
        private bool _playlistFingerprintsDirty;
        private static string PlaylistFingerprintPath =>
            Path.Combine(Plugin.DataPath ?? Path.GetTempPath(), "youtube-playlist-fingerprints.json");

        internal async Task PollAsync(
            string apiKey,
            string watchLaterRaw,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var playlists = watchLaterRaw
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(YouTubeChannel.IsSupportedPublicPlaylistId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            // Clean state for entries that were removed, including when the
            // configuration is now empty or temporarily has no API key.
            var configured = new HashSet<string>(playlists, StringComparer.Ordinal);
            lock (_playlistFingerprintLock)
            {
                ct.ThrowIfCancellationRequested();

                foreach (var stalePlaylist in _lastPlaylistFingerprints.Keys
                             .Where(id => !configured.Contains(id))
                             .ToList())
                {
                    _lastPlaylistFingerprints.Remove(stalePlaylist);
                    _playlistFingerprintsDirty = true;
                }
            }
            Save();

            if (playlists.Count == 0 || string.IsNullOrEmpty(apiKey))
                return;

            var changedPlaylists = new List<string>();
            foreach (var playlist in playlists)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    // Hash five pages plus YouTube's total result count. This
                    // catches appends/removals beyond item 250 without making
                    // very large playlists exhaust the daily API allowance.
                    var snapshot = await YouTubeApi.GetPlaylistSnapshotFreshAsync(
                            apiKey, playlist, 250, ct)
                        .ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    var current = ComputePlaylistFingerprint(snapshot.VideoIds, snapshot.TotalResults);

                    bool hasPrevious;
                    string? previous;
                    bool changed;
                    lock (_playlistFingerprintLock)
                    {
                        ct.ThrowIfCancellationRequested();

                        hasPrevious = _lastPlaylistFingerprints.TryGetValue(playlist, out previous);
                        changed = !hasPrevious || !string.Equals(current, previous, StringComparison.Ordinal);
                        if (changed)
                        {
                            _lastPlaylistFingerprints[playlist] = current;
                            _playlistFingerprintsDirty = true;
                        }
                    }

                    if (hasPrevious && changed) changedPlaylists.Add(playlist);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    YouTubeChannel.LogPublic($"[YT] Auto-refreshed playlist poll failed for {playlist}: {ex.Message}");
                }
            }

            // Keeping the compact fingerprints across process restarts lets
            // the first poll detect changes that happened while Emby was
            // offline. On a first-ever run we establish a baseline without
            // forcing an otherwise unnecessary deep channel refresh.
            ct.ThrowIfCancellationRequested();
            Save();

            foreach (var playlist in changedPlaylists)
                await ChannelRefreshInvoker.RefreshSourceAsync(playlist, ct).ConfigureAwait(false);
        }

        internal static string ComputePlaylistFingerprint(IEnumerable<string> videoIds, int totalResults)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var value = totalResults.ToString(CultureInfo.InvariantCulture)
                        + "\n"
                        + string.Join("\n", videoIds);
            return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));
        }

        internal void Load()
        {
            try
            {
                lock (PlaylistFingerprintFileLock)
                {
                    if (!File.Exists(PlaylistFingerprintPath))
                        return;

                    var json = File.ReadAllText(PlaylistFingerprintPath);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (loaded == null)
                        return;

                    lock (_playlistFingerprintLock)
                    {
                        foreach (var pair in loaded)
                        {
                            if (YouTubeChannel.IsSupportedPublicPlaylistId(pair.Key)
                                && pair.Value is { Length: 64 }
                                && pair.Value.All(Uri.IsHexDigit))
                            {
                                _lastPlaylistFingerprints[pair.Key] = pair.Value;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] Failed to load playlist fingerprints: {ex.Message}");
            }
        }

        internal void Save()
        {
            lock (PlaylistFingerprintFileLock)
            {
                lock (_playlistFingerprintLock)
                {
                    if (!_playlistFingerprintsDirty)
                        return;

                    var path = PlaylistFingerprintPath;
                    var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        var directory = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(directory))
                            Directory.CreateDirectory(directory);

                        File.WriteAllText(tempPath, JsonSerializer.Serialize(_lastPlaylistFingerprints));
                        if (File.Exists(path))
                            File.Replace(tempPath, path, null);
                        else
                            File.Move(tempPath, path);
                        _playlistFingerprintsDirty = false;
                    }
                    catch (Exception ex)
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                        catch { }
                        YouTubeChannel.LogPublic($"[YT] Failed to save playlist fingerprints: {ex.Message}");
                    }
                }
            }
        }
    }
}
