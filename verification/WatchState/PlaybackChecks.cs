using System.Reflection;
using System.Text.Json;
using Emby.YouTubePlugin;
using MediaBrowser.Controller.Session;
using static Emby.YouTubePlugin.ResumeSeekPolicy;

internal static class PlaybackChecks
{
    private const long Second = TimeSpan.TicksPerSecond;

    internal static int Run()
    {
        int passed = 0;
        void Check(string name, bool result)
        {
            if (!result) throw new Exception(name);
            Console.WriteLine("PASS " + name);
            passed++;
        }

        var now = DateTime.UtcNow;
        var intents = new PlaybackIntentStore();
        var first = new PlaybackIntent("42", "owner", "TV", 45 * Second, now);
        var other = first with { DeviceId = "Tablet", StartTimeTicks = 0 };
        intents.Capture(first);
        Check("resume intent rejects wrong user, item and device",
            !intents.TryConsume("guest", 42, "TV", out _, out _)
            && !intents.TryConsume("owner", 21, "TV", out _, out _)
            && !intents.TryConsume("owner", 42, "phone", out _, out _));
        intents.Capture(other);
        Check("simultaneous players require device identity",
            !intents.TryConsume("owner", 42, null, out _, out var ambiguous) && ambiguous);
        Check("consume only the matching resume, preserving the other player's explicit restart",
            intents.TryConsume(" OWNER ", 42, "tv", out var resume, out _) && resume == first
            && intents.TryConsume("owner", 42, null, out var restart, out _) && restart == other
            && !intents.TryConsume("owner", 42, "Tablet", out _, out _));
        intents.Capture(first with { CapturedUtc = now.AddMinutes(-1) });
        Check("stale intent cannot trigger a seek",
            !intents.TryConsume("owner", 42, "TV", out _, out _));
        intents.Capture(first with { DeviceId = "" });
        Check("device omitted at capture is compatible with a later device",
            intents.TryConsume("owner", 42, "TV", out _, out _));
        intents.Capture(first);
        var claims = 0;
        Parallel.For(0, 32, i =>
        {
            if (intents.TryConsume("owner", 42, i % 2 == 0 ? "TV" : null, out _, out _))
                Interlocked.Increment(ref claims);
        });
        Check("concurrent consumption claims only one exact or fallback alias", claims == 1);
        intents.Capture(first);
        intents.Clear();
        Check("unload clears intents", !intents.TryConsume("owner", 42, "TV", out _, out _));

        var pending = new PendingResumeSeek("key", "session", "owner", "video", 42,
            60 * Second, 120 * Second, false, true, true, 1, "play", new(),
            now.AddSeconds(2), now.AddSeconds(90), false, 0, null, 0, null, 0, 0, null, false);
        var ready = ObserveFireTvFallbackProgress(pending, Second, now, out var manual);
        Check("Fire TV waits for both raw progress and the dispatch delay", !manual
            && !CanDispatchFireTvFallback(pending, now.AddSeconds(2))
            && !CanDispatchFireTvFallback(ready, now)
            && CanDispatchFireTvFallback(ready, now.AddSeconds(2)));
        Check("stale, in-flight, repeated and expired seeks are suppressed",
            !CanDispatchFireTvFallback(ready, now.AddSeconds(13))
            && !CanDispatchFireTvFallback(ready with { DispatchInFlight = true }, now.AddSeconds(2))
            && !CanDispatchFireTvFallback(ready with { AttemptsSent = 1 }, now.AddSeconds(2))
            && !CanDispatchFireTvFallback(ready with { LastRawProgressUtc = pending.ExpiresUtc }, pending.ExpiresUtc));
        var unknown = ObserveFireTvFallbackProgress(pending with { RuntimeTicks = 0 }, Second, now, out _);
        Check("live or unknown runtime never establishes readiness", !unknown.HasObservedProgress);
        ObserveFireTvFallbackProgress(ready, 30 * Second, now.AddSeconds(1), out manual);
        Check("Fire TV treats large discontinuity as manual seek", manual);
        var rewound = ObserveFireTvFallbackProgress(ready with { AttemptsSent = 1 }, 0, now.AddSeconds(1), out manual);
        Check("rewind after fallback stops automatic seeking", manual && !rewound.HasObservedProgress);
        Check("raw confirmation requires a position near the intended checkpoint",
            !IsFireTvRawPositionConfirmed(ready, 49 * Second)
            && IsFireTvRawPositionConfirmed(ready, 50 * Second));

        var file = Path.Combine(AppContext.BaseDirectory, "checkpoint-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var store = new ResumeCheckpointStore(file))
            {
                store.Track("owner", "video", 4 * Second, 120 * Second);
                store.Track(null, "video", 35 * Second, 120 * Second);
                Check("short progress and missing identities cannot create checkpoints",
                    !store.TryGet("owner", "video", out _) && !store.TryGet(null, "video", out _));
                store.Track("owner", "video", 45 * Second, 120 * Second);
                store.Track("guest", "video", 37 * Second, 120 * Second);
                store.Save();
                store.Track("owner", "video", 53 * Second, 120 * Second);
            }
            using (var restored = new ResumeCheckpointStore(file))
            {
                restored.Load();
                Check("shutdown flush restores progress inside the ten-second throttle",
                    restored.TryGet("owner", "video", out var last) && last.PositionTicks == 53 * Second);
                Check("per-user restore",
                    restored.TryGet(" owner ", "video", out var saved) && saved == last
                    && restored.TryGet("guest", "video", out var guest) && guest.PositionTicks == 37 * Second
                    && !restored.TryGet("unrelated", "video", out _));
                restored.Track("owner", "video", 54 * Second, 120 * Second, forceSave: true);
                Check("forced stop bypasses the minimum progress delta",
                    restored.TryGet("owner", "video", out var forced) && forced.PositionTicks == 54 * Second);
                restored.Track("owner", "video", 111 * Second, 120 * Second);
                Check("end guard clears only the matching user's checkpoint",
                    !restored.TryGet("owner", "video", out _) && restored.TryGet("guest", "video", out _));
            }
            File.WriteAllText(file, JsonSerializer.Serialize(new {
                entry = new ResumeCheckpointStore.ResumeCheckpoint("owner", "video", 45 * Second, 120 * Second, now.AddDays(-181))
            }));
            using (var expired = new ResumeCheckpointStore(file))
            {
                expired.Load();
                Check("expired checkpoints are discarded", !expired.TryGet("owner", "video", out _));
            }
            File.WriteAllText(file, "{");
            using var damaged = new ResumeCheckpointStore(file);
            damaged.Load();
            Check("damaged checkpoint file does not break startup", !damaged.TryGet("owner", "video", out _));
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
        }

        var (sessions, proxy) = Proxy.Create<ISessionManager>();
        var coordinator = new ResumeSeekCoordinator(sessions, null);
        coordinator.Attach();
        Check("coordinator subscribes to all playback callbacks", proxy.SubscriberCount == 3);
        coordinator.Dispose();
        coordinator.Dispose();
        Check("coordinator unload is idempotent and unsubscribes", proxy.SubscriberCount == 0);

        Check("TV overrides tablet heuristics",
            DeviceClassifier.IsFireTvOrAndroidTv(null, "AFT", null)
            && DeviceClassifier.IsFireTvOrAndroidTv("AndroidTv", null, null)
            && !DeviceClassifier.IsNativeAndroidTablet(true, "Emby for Android TV", "Tab", "SM-X")
            && DeviceClassifier.IsNativeAndroidTablet(true, "Emby for Android", "Tab", null)
            && !DeviceClassifier.IsNativeAndroidTablet(false, "Web", "Tab", null));
        Check("webOS session variants", DeviceClassifier.IsLgOrWebOs(null, null, "Web0S")
            && DeviceClassifier.IsLgOrWebOs("Emby for LG", null, null) && !DeviceClassifier.IsLgOrWebOs(null, null, null));
        var context = new PlaybackInfoPatchContext("42", "Emby Web", "desktop", "browser", "", "",
            45 * Second, true, true, false, false, false);
        var source = YouTubeChannel.MakeWatchSource("shared00001");
        var response = new { MediaSources = new[] { source } };
        PlaybackMediaSources.Normalize(response, "shared00001", context);
        Check("web sources retain official player hints and no transcode plan", source.SupportsDirectPlay
            && !source.SupportsTranscoding && source.Path == YouTubeChannel.GetYouTubeWatchUrl("shared00001", true));
        PlaybackMediaSources.StampYouTubeStartTime(response, 45 * Second);
        PlaybackMediaSources.StampYouTubeStartTime(response, 47 * Second);
        Check("repeat stamping replaces the old start time", source.Path.EndsWith("&t=47s&start=47") && !source.Path.Contains("45"));
        PlaybackMediaSources.Normalize(response, "shared00001", context with { Client = "AndroidTv", IsLikelyNativeAndroid = true });
        Check("Android TV receives only a watch URL and video id",
            source.Path == "https://www.youtube.com/watch?v=shared00001" && !source.IsRemote);
        PlaybackMediaSources.Normalize(response, "shared00001", context with { IsLikelyNativeTheater = true });
        Check("Theater avoids direct play of HTML", !source.SupportsDirectPlay && !source.SupportsDirectStream && !source.SupportsTranscoding);
        source.Path = "https://example.invalid/a.mp4";
        PlaybackMediaSources.StampYouTubeStartTime(response, 45 * Second);
        Check("ordinary sources remain untouched", source.Path == "https://example.invalid/a.mp4");
        var hooks = new[] { "CapturePlaybackInfoPostfix", "SanitizePlaybackInfoPrefix", "AndroidTvList", "AndroidTvDetail",
            "BeginDetail", "EndDetail", "NormalizeYouTubeMediaSources", "IsLikelyNativeTheaterClient" };
        Check("Harmony and compatibility fixture entry points remain discoverable", hooks.All(name =>
            typeof(PlaybackIntentInterceptor).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static) != null));

        var fingerprint = PlaylistPollingService.ComputePlaylistFingerprint(new[] { "first", "second" }, 251);
        Check("playlist fingerprints include order and total beyond page five",
            fingerprint != PlaylistPollingService.ComputePlaylistFingerprint(new[] { "second", "first" }, 251)
            && fingerprint != PlaylistPollingService.ComputePlaylistFingerprint(new[] { "first", "second" }, 252));
        return passed;
    }
}
