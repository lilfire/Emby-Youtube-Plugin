using System.Globalization;

namespace Emby.YouTubePlugin
{
    internal sealed class PlaybackIntentStore
    {
        private static readonly TimeSpan IntentTtl = TimeSpan.FromSeconds(30);
        private readonly Dictionary<string, PlaybackIntent> _intents = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();
        private DateTime _lastCleanupUtc = DateTime.MinValue;

        internal void Clear()
        {
            lock (_gate) _intents.Clear();
        }

        internal void Capture(PlaybackIntent intent)
        {
            lock (_gate)
            {
                CleanupExpired();
                _intents[MakeKey(intent.UserId, intent.ItemId, intent.DeviceId)] = intent;
                if (!string.IsNullOrEmpty(intent.DeviceId))
                    _intents[MakeKey(intent.UserId, intent.ItemId, string.Empty)] = intent;
            }
        }

        internal bool TryConsume(
            string? userId,
            long itemId,
            string? deviceId,
            out PlaybackIntent intent,
            out bool ambiguous)
        {
            lock (_gate)
                return TryConsumeCore(userId, itemId, deviceId, out intent, out ambiguous);
        }

        private bool TryConsumeCore(
            string? userId,
            long itemId,
            string? deviceId,
            out PlaybackIntent intent,
            out bool ambiguous)
        {
            // PlaybackStart consumes the intent once. If nothing was captured,
            // the caller should avoid guessing and simply leave playback alone.
            ambiguous = false;
            CleanupExpired();

            var normalizedUserId = Normalize(userId);
            var normalizedItemId = itemId.ToString(CultureInfo.InvariantCulture);
            var normalizedDeviceId = Normalize(deviceId);

            // Without a device identifier, two simultaneous requests for the
            // same item are ambiguous. Do not borrow another player's start.
            if (string.IsNullOrEmpty(normalizedDeviceId)
                && _intents.Values.Where(candidate =>
                        string.Equals(candidate.UserId, normalizedUserId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(candidate.ItemId, normalizedItemId, StringComparison.OrdinalIgnoreCase)
                        && DateTime.UtcNow - candidate.CapturedUtc <= IntentTtl)
                    .Distinct().Take(2).Count() > 1)
            {
                ambiguous = true;
                intent = default!;
                return false;
            }

            if (TryConsumeKey(MakeKey(normalizedUserId, normalizedItemId, normalizedDeviceId), out intent))
                return true;

            if (TryConsumeCompatibleKey(
                    MakeKey(normalizedUserId, normalizedItemId, string.Empty),
                    normalizedDeviceId,
                    out intent))
                return true;

            // Some clients omit or rename device ids between PlaybackInfo and
            // PlaybackStart. A fresh same-user/same-item intent is still safe.
            foreach (var kvp in _intents.ToArray())
            {
                var candidate = kvp.Value;
                if (!string.Equals(candidate.UserId, normalizedUserId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(candidate.ItemId, normalizedItemId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(normalizedDeviceId)
                    && !string.IsNullOrEmpty(candidate.DeviceId)
                    && !string.Equals(candidate.DeviceId, normalizedDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryConsumeKey(kvp.Key, out intent))
                    return true;
            }

            intent = default!;
            return false;
        }

        private bool TryConsumeKey(string key, out PlaybackIntent intent)
        {
            if (_intents.Remove(key, out intent!)
                && DateTime.UtcNow - intent.CapturedUtc <= IntentTtl)
            {
                RemoveIntentAliases(intent);
                return true;
            }

            intent = default!;
            return false;
        }

        private void RemoveIntentAliases(PlaybackIntent consumed)
        {
            foreach (var pair in _intents)
            {
                if (ReferenceEquals(pair.Value, consumed))
                    _intents.Remove(pair.Key);
            }
        }

        private bool TryConsumeCompatibleKey(
            string key,
            string deviceId,
            out PlaybackIntent intent)
        {
            if (_intents.TryGetValue(key, out var candidate))
            {
                // The shared no-device fallback may have been overwritten by a
                // concurrent request from another device. Never consume that
                // request when both sides identify different devices.
                if (!string.IsNullOrEmpty(deviceId)
                    && !string.IsNullOrEmpty(candidate.DeviceId)
                    && !string.Equals(candidate.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    intent = default!;
                    return false;
                }

                return TryConsumeKey(key, out intent);
            }

            intent = default!;
            return false;
        }

        private void CleanupExpired()
        {
            // Keep the dictionary small and make sure stale intents cannot be
            // reused after a cancelled playback attempt.
            var now = DateTime.UtcNow;
            if (now - _lastCleanupUtc < IntentTtl)
                return;

            _lastCleanupUtc = now;
            foreach (var kvp in _intents)
            {
                if (now - kvp.Value.CapturedUtc > IntentTtl)
                    _intents.Remove(kvp.Key);
            }
        }

        private static string MakeKey(string userId, string itemId, string deviceId)
        {
            return $"{Normalize(userId)}|{Normalize(itemId)}|{Normalize(deviceId)}";
        }

        internal static string Normalize(string? value)
        {
            return (value ?? string.Empty).Trim();
        }
    }
}
