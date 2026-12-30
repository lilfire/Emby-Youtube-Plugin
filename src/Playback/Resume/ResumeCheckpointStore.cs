using System.Collections.Concurrent;
using System.Text.Json;
using static Emby.YouTubePlugin.ResumeSeekPolicy;

namespace Emby.YouTubePlugin
{
    internal sealed class ResumeCheckpointStore : IDisposable
    {
        private readonly ConcurrentDictionary<string, ResumeCheckpoint> _resumeCheckpoints = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTime> _lastResumeCheckpointFlushByKey = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _resumeCheckpointFileLock = new();
        private Timer? _resumeCheckpointSaveTimer;
        private int _resumeCheckpointsDirty;
        private static readonly TimeSpan ResumeCheckpointFlushDelay = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan ResumeCheckpointFlushInterval = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan ResumeCheckpointTtl = TimeSpan.FromDays(180);

        internal sealed record ResumeCheckpoint(
            string UserId,
            string VideoId,
            long PositionTicks,
            long RuntimeTicks,
            DateTime UpdatedUtc);

        private readonly string? _file;
        private string ResumeCheckpointPath => _file ??
            Path.Combine(Plugin.DataPath ?? Path.GetTempPath(), "youtube-resume-checkpoints.json");

        internal ResumeCheckpointStore(string? file = null) => _file = file;

        public void Dispose()
        {
            lock (_resumeCheckpointFileLock)
            {
                _resumeCheckpointSaveTimer?.Dispose();
                _resumeCheckpointSaveTimer = null;
                SaveUnderLock();
            }
        }

        internal void Track(
            string? userId,
            string videoId,
            long positionTicks,
            long runtimeTicks,
            bool forceSave = false)
        {
            if (string.IsNullOrWhiteSpace(videoId))
                return;

            var normalizedUserId = NormalizeResumeComponent(userId);
            var normalizedVideoId = NormalizeResumeComponent(videoId);
            if (string.IsNullOrEmpty(normalizedVideoId))
                return;

            if (positionTicks < ResumeSeekMinimumTicks)
                return;

            if (runtimeTicks > 0 && runtimeTicks - positionTicks < ResumeSeekEndGuardTicks)
            {
                Remove(normalizedUserId, normalizedVideoId);
                return;
            }

            var checkpoint = new ResumeCheckpoint(
                normalizedUserId,
                normalizedVideoId,
                positionTicks,
                runtimeTicks,
                DateTime.UtcNow);

            if (string.IsNullOrEmpty(normalizedUserId))
                return;

            var key = MakeResumeCheckpointKey(normalizedUserId, normalizedVideoId);
            if (!forceSave
                && _resumeCheckpoints.TryGetValue(key, out var existing)
                && Math.Abs(existing.PositionTicks - positionTicks) < TimeSpan.TicksPerSecond * 3
                && DateTime.UtcNow - existing.UpdatedUtc < ResumeCheckpointFlushInterval)
            {
                return;
            }

            _resumeCheckpoints[key] = checkpoint;

            if (forceSave
                || !_lastResumeCheckpointFlushByKey.TryGetValue(key, out var lastFlush)
                || DateTime.UtcNow - lastFlush >= ResumeCheckpointFlushInterval)
            {
                _lastResumeCheckpointFlushByKey[key] = DateTime.UtcNow;
                MarkResumeCheckpointsDirty();
            }
            else
            {
                // Keep the write throttle, but include the newest progress in the final flush.
                Interlocked.Exchange(ref _resumeCheckpointsDirty, 1);
            }
        }

        internal bool TryGet(string? userId, string videoId, out ResumeCheckpoint checkpoint)
        {
            checkpoint = default!;
            var normalizedUserId = NormalizeResumeComponent(userId);
            var normalizedVideoId = NormalizeResumeComponent(videoId);
            if (string.IsNullOrEmpty(normalizedUserId) || string.IsNullOrEmpty(normalizedVideoId))
                return false;

            var key = MakeResumeCheckpointKey(normalizedUserId, normalizedVideoId);
            if (!_resumeCheckpoints.TryGetValue(key, out var candidate))
                return false;

            if (DateTime.UtcNow - candidate.UpdatedUtc > ResumeCheckpointTtl
                || candidate.PositionTicks < ResumeSeekMinimumTicks
                || candidate.RuntimeTicks > 0 && candidate.RuntimeTicks - candidate.PositionTicks < ResumeSeekEndGuardTicks)
            {
                Remove(normalizedUserId, normalizedVideoId);
                return false;
            }

            checkpoint = candidate;
            return true;
        }

        internal void Remove(string? userId, string? videoId)
        {
            var normalizedUserId = NormalizeResumeComponent(userId);
            var normalizedVideoId = NormalizeResumeComponent(videoId);
            if (string.IsNullOrEmpty(normalizedUserId) || string.IsNullOrEmpty(normalizedVideoId))
                return;

            var key = MakeResumeCheckpointKey(normalizedUserId, normalizedVideoId);
            if (_resumeCheckpoints.TryRemove(key, out _))
            {
                _lastResumeCheckpointFlushByKey.TryRemove(key, out _);
                MarkResumeCheckpointsDirty();
            }
        }

        internal void Load()
        {
            try
            {
                var path = ResumeCheckpointPath;
                if (!File.Exists(path))
                    return;

                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, ResumeCheckpoint>>(json);
                if (loaded == null)
                    return;

                var cutoff = DateTime.UtcNow - ResumeCheckpointTtl;
                foreach (var kvp in loaded)
                {
                    var checkpoint = kvp.Value;
                    if (checkpoint.UpdatedUtc < cutoff
                        || checkpoint.PositionTicks < ResumeSeekMinimumTicks
                        || string.IsNullOrEmpty(checkpoint.UserId)
                        || string.IsNullOrEmpty(checkpoint.VideoId))
                    {
                        continue;
                    }

                    // Rebuild the key from the value so the in-memory dictionary's
                    // OrdinalIgnoreCase contract holds regardless of how the JSON
                    // was serialized.
                    var key = MakeResumeCheckpointKey(checkpoint.UserId, checkpoint.VideoId);
                    _resumeCheckpoints[key] = checkpoint;
                }

                PluginLog.Write($"[YT] Loaded {_resumeCheckpoints.Count} YouTube resume checkpoints.");
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Failed to load YouTube resume checkpoints: {ex.Message}");
            }
        }

        private void MarkResumeCheckpointsDirty()
        {
            Interlocked.Exchange(ref _resumeCheckpointsDirty, 1);

            lock (_resumeCheckpointFileLock)
            {
                _resumeCheckpointSaveTimer ??= new Timer(_ => Save(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _resumeCheckpointSaveTimer.Change(ResumeCheckpointFlushDelay, Timeout.InfiniteTimeSpan);
            }
        }

        internal void Save()
        {
            // Serialize snapshot creation and replacement with the final shutdown flush.
            lock (_resumeCheckpointFileLock)
                SaveUnderLock();
        }

        private void SaveUnderLock()
        {
            if (Interlocked.Exchange(ref _resumeCheckpointsDirty, 0) == 0)
                return;

            try
            {
                var cutoff = DateTime.UtcNow - ResumeCheckpointTtl;
                foreach (var kvp in _resumeCheckpoints)
                {
                    if (kvp.Value.UpdatedUtc < cutoff
                        && _resumeCheckpoints.TryRemove(new KeyValuePair<string, ResumeCheckpoint>(kvp.Key, kvp.Value)))
                    {
                        _lastResumeCheckpointFlushByKey.TryRemove(kvp.Key, out _);
                    }
                }

                // Trim the flush-tracker for keys that no longer exist so this
                // dictionary does not grow unbounded over the plugin lifetime.
                foreach (var flushKey in _lastResumeCheckpointFlushByKey.Keys)
                {
                    if (!_resumeCheckpoints.ContainsKey(flushKey))
                        _lastResumeCheckpointFlushByKey.TryRemove(flushKey, out _);
                }

                var snapshot = _resumeCheckpoints.ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
                var path = ResumeCheckpointPath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(snapshot);
                // Write to a sibling temp file and replace atomically so a
                // crash mid-write never leaves a truncated/corrupt JSON.
                var tempPath = path + ".tmp";
                File.WriteAllText(tempPath, json);
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _resumeCheckpointsDirty, 1);
                // Re-arm the timer so we keep retrying even if no further
                // playback progress arrives to trigger another mark-dirty.
                _resumeCheckpointSaveTimer?.Change(ResumeCheckpointFlushDelay, Timeout.InfiniteTimeSpan);

                PluginLog.Write($"[YT] Failed to save YouTube resume checkpoints: {ex.Message}");
            }
        }

        private static string MakeResumeCheckpointKey(string userId, string videoId) =>
            $"{NormalizeResumeComponent(userId)}|{NormalizeResumeComponent(videoId)}";

        private static string NormalizeResumeComponent(string? value) =>
            (value ?? string.Empty).Trim();
    }
}
