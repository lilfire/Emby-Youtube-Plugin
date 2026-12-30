using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Common;

namespace Emby.YouTubePlugin
{
    internal static class ChannelRefreshInvoker
    {
        public const int RootRefreshDepth = 1;
        public const int ContentRefreshDepth = 3;
        private static IChannelManager? _channelMgr;
        private static IChannel? _registeredChannel;
        private static int _refreshAgainRequested;
        private static int _nonSkippableRefreshRequested;
        private static int _nextRefreshDepth = RootRefreshDepth;

        // Serializes channel refreshes. Save-triggered refreshes, watch-later
        // changes and bootstrap config-hash mismatches all funnel through the
        // same lock so we never run two YouTube scans at the same time.
        private static readonly SemaphoreSlim RefreshGate = new(1, 1);

        // True while Emby's RefreshChannelContent is actively persisting channel
        // items. The sort-name and image repair queues check this so they never
        // write to library.db at the same time as the refresh; concurrent writers
        // make SQLite fail with "Busy: database is locked" on macOS Emby.
        private static int _refreshActive;

        // Monotonic stamp of the last GetChannelItems call. RefreshChannelContent
        // drives that method whether the refresh was started by the plugin or by
        // Emby's own "Refresh Internet Channels" scheduled task, so it lets the
        // repair queues also back off during Emby-initiated scans (which never
        // set _refreshActive). Treated as "scan active" for a short quiet window.
        private static long _lastChannelScanTicks;
        // Emby's deep channel scan calls GetChannelItems in bursts with long
        // quiet stretches between folders — a 78 s gap was observed mid-scan in
        // the 2026-06-01 19:46 log. The window must out-last those gaps, or the
        // gate would briefly report "quiet" mid-scan and let the repair queue /
        // a redundant plugin refresh slip in. 120 s covers the observed gaps
        // with margin; the only cost is cosmetic sort/image repairs pausing a
        // bit longer after the last scan or a UI browse.
        private const long ScanQuietWindowMs = 120000;

        // A change-driven refresh (config save / watch-later) must still be
        // applied, so instead of skipping it waits for an in-progress scan to go
        // quiet, then refreshes alone. Bounded so it can never wait forever:
        // covers Emby's observed ~3.5 min scan plus the quiet-window settle time
        // with margin, then refreshes anyway as a last resort.
        private static readonly TimeSpan MaxScanWait = TimeSpan.FromMinutes(7);
        private static readonly TimeSpan ScanWaitPollDelay = TimeSpan.FromSeconds(3);

        public static void NoteChannelScanActivity()
            => Volatile.Write(ref _lastChannelScanTicks, Environment.TickCount64);

        public static bool IsRefreshInProgress
        {
            get
            {
                if (Volatile.Read(ref _refreshActive) != 0 || YouTubeWatchStateScan.IsActive)
                    return true;

                var last = Volatile.Read(ref _lastChannelScanTicks);
                return last != 0 && Environment.TickCount64 - last < ScanQuietWindowMs;
            }
        }

        public static void Initialize(IChannelManager channelManager)
        {
            _channelMgr = channelManager;
            _registeredChannel = null;
        }

        internal static async Task RefreshSourceAsync(string id, CancellationToken token)
        {
            await RefreshGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!EnsureChannelManager()) return;
                var folder = YouTubeChannel.SourceFolder(id);
                YouTubeChannel.InvalidateListing(folder);
                YouTubeChannel.Targeted.Value = id;
                Interlocked.Increment(ref _refreshActive);
                try
                {
                    await _channelMgr!.RefreshChannelContent(_registeredChannel!, ContentRefreshDepth,
                        folder, token).ConfigureAwait(false);
                }
                finally
                {
                    YouTubeChannel.Targeted.Value = null;
                    Interlocked.Decrement(ref _refreshActive);
                    PluginEntryPoint.RequestFolderWatchStateSync();
                    PluginEntryPoint.RequestHomeSectionSync("YouTube upload");
                }
            }
            finally
            {
                RefreshGate.Release();
                if (Interlocked.Exchange(ref _refreshAgainRequested, 0) == 1)
                    _ = Task.Run(() => TriggerRefreshAsync());
            }
        }

        public static async Task TriggerRefreshAsync(int requestedDepth = RootRefreshDepth, bool skipIfScanActive = false)
        {
            RaiseNextRefreshDepth(requestedDepth);
            if (!skipIfScanActive)
                Interlocked.Exchange(ref _nonSkippableRefreshRequested, 1);

            if (!await RefreshGate.WaitAsync(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false))
            {
                // A refresh is already in flight. Queue one follow-up pass so
                // settings saved mid-refresh are still picked up afterwards.
                Interlocked.Exchange(ref _refreshAgainRequested, 1);
                YouTubeChannel.LogPublic($"[YT] TriggerRefresh: queued follow-up depth {NormalizeRefreshDepth(requestedDepth)} (refresh already in progress)");
                return;
            }

            try
            {
                while (true)
                {
                    var refreshDepth = ConsumeNextRefreshDepth();
                    var maySkipIfScanActive = Interlocked.Exchange(
                        ref _nonSkippableRefreshRequested,
                        0) == 0;
                    await TriggerRefreshCoreAsync(refreshDepth, maySkipIfScanActive).ConfigureAwait(false);

                    if (Interlocked.Exchange(ref _refreshAgainRequested, 0) != 1)
                        break;

                    YouTubeChannel.LogPublic("[YT] TriggerRefresh: running queued follow-up");
                }
            }
            finally
            {
                RefreshGate.Release();

                if (Interlocked.Exchange(ref _refreshAgainRequested, 0) == 1)
                {
                    var maySkipIfScanActive = Volatile.Read(ref _nonSkippableRefreshRequested) == 0;
                    _ = Task.Run(() => TriggerRefreshAsync(RootRefreshDepth, maySkipIfScanActive));
                }
            }
        }

        private static async Task TriggerRefreshCoreAsync(int refreshDepth, bool skipIfScanActive = false)
        {
            try
            {
                if (!EnsureChannelManager())
                {
                    YouTubeChannel.LogPublic("[YT] TriggerRefresh: ChannelManager not ready (will retry on next poll)");
                    return;
                }

                // Emby serializes refreshes of the same channel, so if its own
                // "Refresh Internet Channels" task (or another scan) is already
                // walking the YouTube channel, launching our RefreshChannelContent
                // now makes it block behind that scan and trip the 120 s timeout
                // below — and re-run the whole YouTube API scan a second time.
                // This is exactly what happened on 2026-06-01 19:46: the
                // post-upgrade refresh fired 33 s into Emby's scheduled scan and
                // timed out at 120 s while Emby's scan finished fine on its own.
                if (IsRefreshInProgress)
                {
                    if (skipIfScanActive)
                    {
                        // Pure repopulation (post-upgrade): Emby's scan already
                        // does exactly this, so there is nothing to add — yield
                        // entirely rather than duplicate the scan.
                        YouTubeChannel.LogPublic("[YT] TriggerRefresh: skipped; a channel scan is already in progress (it will populate the channel)");
                        return;
                    }

                    // Change-driven refresh (config save / watch-later): the
                    // user's change must be applied, so don't skip. Wait for the
                    // in-progress scan to go quiet, then refresh alone — never
                    // concurrently — so the change still lands without the
                    // collision/timeout.
                    YouTubeChannel.LogPublic("[YT] TriggerRefresh: a channel scan is in progress; waiting for it to finish before refreshing");
                    var waited = TimeSpan.Zero;
                    while (IsRefreshInProgress && waited < MaxScanWait)
                    {
                        await Task.Delay(ScanWaitPollDelay).ConfigureAwait(false);
                        waited += ScanWaitPollDelay;
                    }

                    if (IsRefreshInProgress)
                        YouTubeChannel.LogPublic($"[YT] TriggerRefresh: scan still active after {MaxScanWait.TotalSeconds:0}s; refreshing anyway");
                    else
                        YouTubeChannel.LogPublic($"[YT] TriggerRefresh: scan finished after ~{waited.TotalSeconds:0}s; refreshing now");
                }

                YouTubeChannel.LogPublic($"[YT] TriggerRefresh: invoking RefreshChannelContent on registered YouTube channel (depth {refreshDepth})");

                // Hold the gate up for the whole refresh so the repair queues
                // never write to library.db while Emby is persisting channel
                // items. The gate is cleared by a continuation on the REAL task,
                // so it survives even when the refresh runs past our 120 s
                // tracking window below. Clearing it early on the timeout would
                // let the repair queue resume while Emby is still persisting and
                // re-trigger Emby's own SaveItems "database is locked" (the empty
                // home-screen symptom) — which retry/backoff cannot rescue
                // because it is Emby's write, not ours, that fails.
                Interlocked.Increment(ref _refreshActive);
                var gateHandedOff = false;
                try
                {
                    var task = _channelMgr!.RefreshChannelContent(
                        _registeredChannel!,
                        refreshDepth,
                        null,
                        CancellationToken.None);

                    if (task == null)
                    {
                        YouTubeChannel.LogPublic("[YT] TriggerRefresh: completed (no refresh task)");
                        PluginEntryPoint.RequestHomeSectionSync("channel refresh completed");
                        return;
                    }

                    // From here the continuation owns dropping the gate, when
                    // Emby actually finishes (success, fault or cancel).
                    _ = task.ContinueWith(
                        completedTask =>
                        {
                            Interlocked.Decrement(ref _refreshActive);
                            if (completedTask.Status == TaskStatus.RanToCompletion)
                            {
                                PluginEntryPoint.RequestFolderWatchStateSync();
                                PluginEntryPoint.RequestHomeSectionSync(
                                    "channel refresh completed");
                            }
                            else YouTubeWatchStateScan.MarkAllIncomplete();
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    gateHandedOff = true;

                    var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(120))).ConfigureAwait(false);
                    if (completed != task)
                    {
                        // Stop blocking the plugin's refresh loop, but leave the
                        // gate up; the continuation drops it once Emby finishes,
                        // keeping the repair queue paused until then.
                        YouTubeChannel.LogPublic("[YT] TriggerRefresh still running after 120s; gate held until Emby finishes");
                        return;
                    }

                    await task.ConfigureAwait(false);
                    YouTubeChannel.LogPublic("[YT] TriggerRefresh: completed");
                }
                finally
                {
                    // If the gate was never handed to the continuation (null task
                    // or a synchronous throw before hand-off), drop it here so it
                    // can never stick.
                    if (!gateHandedOff)
                        Interlocked.Decrement(ref _refreshActive);
                }
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] TriggerRefresh failed: {ex.Message}");
            }
        }

        private static void RaiseNextRefreshDepth(int requestedDepth)
        {
            var normalized = NormalizeRefreshDepth(requestedDepth);

            while (true)
            {
                var current = Volatile.Read(ref _nextRefreshDepth);
                if (current >= normalized)
                    return;

                if (Interlocked.CompareExchange(ref _nextRefreshDepth, normalized, current) == current)
                    return;
            }
        }

        private static int ConsumeNextRefreshDepth()
        {
            return NormalizeRefreshDepth(
                Interlocked.Exchange(ref _nextRefreshDepth, RootRefreshDepth));
        }

        private static int NormalizeRefreshDepth(int requestedDepth)
        {
            if (requestedDepth < RootRefreshDepth)
                return RootRefreshDepth;

            return Math.Min(requestedDepth, ContentRefreshDepth);
        }

        private static bool EnsureChannelManager()
        {
            if (_channelMgr != null && _registeredChannel != null)
                return true;

            if (_channelMgr == null) return false;

            _registeredChannel = FindRegisteredYouTubeChannel();
            return _registeredChannel != null;
        }

        private static IChannel? FindRegisteredYouTubeChannel()
        {
            if (_channelMgr == null)
                return null;

            try
            {
                return _channelMgr.GetChannel<YouTubeChannel>();
            }
            catch (Exception ex)
            {
                YouTubeChannel.LogPublic($"[YT] TriggerRefresh: GetChannel<YouTubeChannel> failed: {ex.Message}");
                return null;
            }
        }
    }
}
