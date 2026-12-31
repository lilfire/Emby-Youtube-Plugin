using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using System.Collections.Concurrent;
using System.Reflection;
using static Emby.YouTubePlugin.ResumeSeekPolicy;

namespace Emby.YouTubePlugin
{
    internal sealed class ResumeSeekCoordinator : IDisposable
    {
        private readonly ConcurrentDictionary<string, DateTime> _resumeSeeksInFlight = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, PendingResumeSeek> _pendingResumeSeeks = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ResumeSeekTerminal> _resumeSeekTerminals = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _resumeTrackingFloorsBySession = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly CancellationToken _lifetimeToken;
        private readonly object _resumeDispatchLifetimeGate = new();
        private readonly ISessionManager? _sessionManager;
        private readonly IUserDataManager? _userDataManager;
        private int _disposed;
        private long _nextResumeSeekGeneration;
        private static readonly TimeSpan ResumeSeekDelay = TimeSpan.FromMilliseconds(1800);
        private static readonly TimeSpan ResumeSeekRetryDelay = TimeSpan.FromMilliseconds(1400);
        private static readonly TimeSpan FireTvFallbackWindow = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan ResumeSeekRetiredTtl = TimeSpan.FromMinutes(2);
        // Grace window after a sent seek during which we wait for the client to
        // actually process it. Without this, a Progress event that was emitted
        // BEFORE the seek landed would falsely trigger another jump.
        private static readonly TimeSpan ResumeSeekPostSendGrace = TimeSpan.FromSeconds(3);
        private const int ResumeSeekMaxAttempts = 5;
        private sealed record ResumeSeekTerminal(string? UserId, DateTime UpdatedUtc, bool Active, string Reason);
        private readonly ResumeCheckpointStore _checkpoints = new();

        internal ResumeSeekCoordinator(ISessionManager? sessionManager, IUserDataManager? userDataManager)
        {
            _sessionManager = sessionManager;
            _userDataManager = userDataManager;
            _lifetimeToken = _lifetimeCts.Token;
        }

        internal void LoadCheckpoints() => _checkpoints.Load();

        public void Dispose()
        {
            lock (_resumeDispatchLifetimeGate)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                _lifetimeCts.Cancel();
                _pendingResumeSeeks.Clear();
                _resumeSeekTerminals.Clear();
                _resumeSeeksInFlight.Clear();
            }

            if (_sessionManager != null)
            {
                _sessionManager.PlaybackStart -= OnPlaybackStart;
                _sessionManager.PlaybackProgress -= OnPlaybackProgress;
                _sessionManager.PlaybackStopped -= OnPlaybackStopped;
            }

            _checkpoints.Dispose();
            _lifetimeCts.Dispose();
        }

        internal void Attach()
        {
            try
            {
                if (_sessionManager == null)
                {
                    PluginLog.Write("[YT] Resume seek hook disabled; session manager not available.");
                    return;
                }

                _sessionManager.PlaybackStart += OnPlaybackStart;
                _sessionManager.PlaybackProgress += OnPlaybackProgress;
                _sessionManager.PlaybackStopped += OnPlaybackStopped;
                PluginLog.Write("[YT] Resume seek hooks attached.");
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Failed to attach resume seek hook: {ex.Message}");
            }
        }

        private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
        {
            lock (_resumeDispatchLifetimeGate)
            {
                if (!IsDisposingOrDisposed())
                    OnPlaybackStartCore(sender, e);
            }
        }

        private void OnPlaybackStartCore(object? sender, PlaybackProgressEventArgs e)
        {
            try
            {
                if (_sessionManager == null)
                    return;

                var item = e.Item;
                var session = e.Session;
                if (item == null || session == null || string.IsNullOrEmpty(session.Id))
                    return;

                // Reserve every exact playback identity, including local and
                // live items. That active replacement is what makes delayed
                // Progress/Stop callbacks from the prior YouTube playback
                // harmless; only eligible YouTube VOD continues to scheduling.
                var key = GetResumeSeekKey(e, item);
                if (!TryBeginResumePlayback(key, session))
                    return;

                var videoId = YouTubeImageProvider.TryGetVideoId(item);
                if (string.IsNullOrEmpty(videoId))
                    return;

                // A live/upcoming YouTube item has no stable timeline to resume.
                // Seeking it can jump behind the live edge and trigger reloads on
                // resource-constrained TV clients, so consume any captured intent
                // and keep both plugin and native resume handling out of this path.
                if (IsYouTubeLiveItem(item))
                {
                    PlaybackIntentInterceptor.TryConsume(
                        session.UserId,
                        item.InternalId,
                        session.DeviceId,
                        out _);
                    _checkpoints.Remove(session.UserId, videoId);
                    PluginLog.Write($"[YT] Resume disabled for live YouTube video {videoId}.");
                    return;
                }

                if (string.IsNullOrEmpty(e.PlaySessionId) || string.IsNullOrEmpty(session.UserId))
                {
                    PluginLog.Write("[YT] Resume seek skipped; playback session or user identity is missing.");
                    return;
                }

                var runtimeTicks = item.RunTimeTicks.GetValueOrDefault();
                if (session.AdditionalUsers?.Length is not > 0)
                    PersonalYouTubeJobs.Current?.Remote?.History?.Shared(session.UserId, e.PlaySessionId, videoId,
                        runtimeTicks, YouTubeHistory.Event.Start, e.PlaybackPositionTicks, IsPlaybackPaused(e, session));
                long positionTicks;
                var isFireTvOrAndroidTv = IsLikelyFireTvOrAndroidTvSession(session);

                if (PlaybackIntentInterceptor.TryConsumeForResume(
                        session.UserId,
                        item.InternalId,
                        session.DeviceId,
                        out var intent,
                        out var ambiguousIntent))
                {
                    positionTicks = intent.StartTimeTicks;

                    if (positionTicks < ResumeSeekMinimumTicks)
                    {
                        // A captured StartTimeTicks=0 is the client's explicit
                        // play-from-beginning request for every client type.
                        // A mere recent-session timestamp cannot prove a
                        // reconnect strongly enough to override that choice.
                        _checkpoints.Remove(session.UserId, videoId);
                        PluginLog.Write($"[YT] Resume seek skipped for {videoId}; play from beginning was requested.");
                        return;
                    }
                }
                else if (ambiguousIntent)
                {
                    PluginLog.Write($"[YT] Resume seek skipped for {videoId}; multiple device intents were ambiguous.");
                    return;
                }
                else if (_checkpoints.TryGet(session.UserId, videoId, out var checkpoint))
                {
                    positionTicks = checkpoint.PositionTicks;
                    runtimeTicks = runtimeTicks > 0 ? runtimeTicks : checkpoint.RuntimeTicks;
                    PluginLog.Write($"[YT] Resume seek using plugin checkpoint for {videoId}; playback intent was not captured.");
                }
                else
                {
                    PluginLog.Write($"[YT] Resume seek skipped for {videoId}; no playback intent or checkpoint was available.");
                    return;
                }

                if (runtimeTicks > 0 && runtimeTicks - positionTicks < ResumeSeekEndGuardTicks)
                {
                    _checkpoints.Remove(session.UserId, videoId);
                    return;
                }

                // Protect the requested resume point even on TV clients where
                // server-side seek commands are intentionally suppressed. A
                // Fire TV that briefly reports zero/the beginning while its
                // YouTube player consumes URL start= must not overwrite a good
                // checkpoint and break the next resume attempt.
                _resumeTrackingFloorsBySession[session.Id] = Math.Max(
                    ResumeSeekMinimumTicks,
                    positionTicks - ResumeSeekEndGuardTicks);

                // LG/webOS players remain URL/player-start only. Fire TV and
                // Android TV get one guarded fallback below, but only after
                // fresh playback progress proves that the native URL start
                // did not take effect.
                if (ShouldSuppressServerSideResumeSeek(session))
                {
                    PluginLog.Write($"[YT] Resume seek skipped for {videoId}; TV player will use the URL/player start only.");
                    return;
                }

                var generation = Interlocked.Increment(ref _nextResumeSeekGeneration);
                var now = DateTime.UtcNow;
                var pending = new PendingResumeSeek(
                    key,
                    session.Id,
                    session.UserId,
                    videoId,
                    item.InternalId,
                    positionTicks,
                    runtimeTicks,
                    // Every client gets one raw-progress-confirmed fallback.
                    !isFireTvOrAndroidTv,
                    isFireTvOrAndroidTv,
                    true,
                    generation,
                    e.PlaySessionId ?? string.Empty,
                    new ResumeSeekDispatchGate(),
                    now + ResumeSeekDelay,
                    now + FireTvFallbackWindow,
                    false,
                    0,
                    null,
                    0,
                    null,
                    0,
                    0,
                    null,
                    false);

                lock (_resumeDispatchLifetimeGate)
                {
                    // PlaybackStart can race a matching Stop or a replacement
                    // Start after TryBegin reserved this identity. Do not let
                    // that stale Start insert a pending seek afterwards.
                    if (!IsResumePlaybackReservationCurrent(key, session.UserId)
                        || _pendingResumeSeeks.ContainsKey(key))
                    {
                        return;
                    }

                    _pendingResumeSeeks[key] = pending;
                }

                SchedulePendingResumeSeek(key, generation, ResumeSeekDelay, "delayed start");
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackStart resume hook failed: {ex.Message}");
            }
        }

        private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
        {
            lock (_resumeDispatchLifetimeGate)
            {
                if (!IsDisposingOrDisposed())
                    OnPlaybackStoppedCore(sender, e);
            }
        }

        private void OnPlaybackStoppedCore(object? sender, PlaybackStopEventArgs e)
        {
            var item = e.Item;
            var session = e.Session;
            var sessionId = session?.Id;
            var videoId = item == null ? null : YouTubeImageProvider.TryGetVideoId(item);
            var stopKey = item == null || session == null
                ? null
                : GetResumeSeekKey(session.Id, session.UserId, e.PlaySessionId, item.InternalId);
            var isStaleStop = !string.IsNullOrEmpty(sessionId)
                              && !string.IsNullOrEmpty(stopKey)
                              && HasOtherActiveResumePlayback(sessionId, stopKey);

            try
            {
                if (isStaleStop)
                    return;

                if (item != null && !string.IsNullOrEmpty(videoId))
                {
                    if (session != null && session.AdditionalUsers?.Length is not > 0 && !IsYouTubeLiveItem(item))
                        PersonalYouTubeJobs.Current?.Remote?.History?.Shared(session.UserId, e.PlaySessionId, videoId,
                            item.RunTimeTicks.GetValueOrDefault(), YouTubeHistory.Event.Stop, e.PlaybackPositionTicks);
                    if (IsYouTubeLiveItem(item))
                    {
                        // Never recreate a live-stream checkpoint on Stop after
                        // Start/Progress deliberately removed it.
                        _checkpoints.Remove(session?.UserId, videoId);
                    }
                    else if (e.PlayedToCompletion)
                    {
                        _checkpoints.Remove(session?.UserId, videoId);
                    }
                    else if (!HasPendingObservedResumeSeek(sessionId, item.InternalId))
                    {
                        var stopPositionTicks = GetPlaybackPositionTicks(e.PlaybackPositionTicks, session);
                        if (CanTrackPlaybackPosition(sessionId, stopPositionTicks))
                        {
                            _checkpoints.Track(
                                session?.UserId,
                                videoId,
                                stopPositionTicks,
                                item.RunTimeTicks.GetValueOrDefault(),
                                forceSave: true);
                            SaveNativeResumePosition(
                                item,
                                session,
                                stopPositionTicks,
                                UserDataSaveReason.PlaybackProgress);
                        }
                        else
                        {
                            RestoreProtectedNativeResumePosition(item, session, videoId);
                        }
                    }
                    else
                    {
                        // Emby itself can persist a beginning/ad report while
                        // the fallback is pending. Reassert the original
                        // checkpoint, but never track that unconfirmed value.
                        RestoreProtectedNativeResumePosition(item, session, videoId);
                    }

                    _checkpoints.Save();
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackStopped resume tracking failed: {ex.Message}");
            }
            finally
            {
                if (!string.IsNullOrEmpty(sessionId))
                {
                    if (!string.IsNullOrEmpty(stopKey))
                    {
                        if (_pendingResumeSeeks.TryGetValue(stopKey, out var pending))
                            TerminalizePendingResumeSeek(stopKey, pending, "stopped");
                        RetireResumeSeekTerminal(stopKey, session?.UserId, "stopped");
                    }
                    var preserveReplacementState = isStaleStop
                        || !string.IsNullOrEmpty(stopKey)
                           && HasOtherActiveResumePlayback(sessionId, stopKey);
                    if (!preserveReplacementState)
                    {
                        if (!_pendingResumeSeeks.Values.Any(p =>
                            string.Equals(p.SessionId, sessionId, StringComparison.Ordinal)))
                        {
                            _resumeTrackingFloorsBySession.TryRemove(sessionId, out _);
                        }
                    }
                }
            }
        }

        private void CancelPendingResumeSeeksForSession(string sessionId, string? exceptKey = null)
        {
            foreach (var kvp in _pendingResumeSeeks)
            {
                if (string.Equals(kvp.Value.SessionId, sessionId, StringComparison.Ordinal)
                    && !string.Equals(kvp.Key, exceptKey, StringComparison.Ordinal))
                {
                    TerminalizePendingResumeSeek(kvp.Key, kvp.Value, "replaced playback");
                }
            }

            // The in-flight stamps share the "<sessionId>|..." key prefix. Drop
            // them with the pending seeks; otherwise every playback leaves one
            // entry behind for the lifetime of the process.
            var prefix = sessionId + "|";
            foreach (var key in _resumeSeeksInFlight.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    _resumeSeeksInFlight.TryRemove(key, out _);
            }
        }

        private bool TryBeginResumePlayback(string key, SessionInfo session)
        {
            lock (_resumeDispatchLifetimeGate)
            {
                CleanupResumeSeekTerminals();
                if (HasResumeSeekTerminal(key, session.UserId))
                {
                    PluginLog.Write("[YT] Resume seek skipped; this playback identity already reached a terminal state.");
                    return false;
                }

                if (_pendingResumeSeeks.ContainsKey(key))
                {
                    PluginLog.Write("[YT] Resume seek skipped; duplicate PlaybackStart retained the existing pending playback.");
                    return false;
                }

                CancelPendingResumeSeeksForSession(session.Id, key);
                RetireOtherResumeSeekTerminals(session.Id, key, "new playback");
                _resumeTrackingFloorsBySession.TryRemove(session.Id, out _);
                _resumeSeekTerminals[key] = new ResumeSeekTerminal(
                    session.UserId,
                    DateTime.UtcNow,
                    Active: true,
                    Reason: "playback started");
                return true;
            }
        }

        private bool HasResumeSeekTerminal(string key, string? userId) =>
            _resumeSeekTerminals.TryGetValue(key, out var terminal)
            && string.Equals(terminal.UserId, userId, StringComparison.Ordinal);

        private bool IsResumePlaybackReservationCurrent(string key, string? userId) =>
            _resumeSeekTerminals.TryGetValue(key, out var terminal)
            && terminal.Active
            && string.Equals(terminal.UserId, userId, StringComparison.Ordinal);

        private bool HasOtherActiveResumePlayback(string sessionId, string key)
        {
            var prefix = sessionId + "|";
            return _resumeSeekTerminals.Any(terminal =>
                terminal.Value.Active
                && terminal.Key.StartsWith(prefix, StringComparison.Ordinal)
                && !string.Equals(terminal.Key, key, StringComparison.Ordinal));
        }

        private void TerminalizePendingResumeSeek(
            string key,
            PendingResumeSeek pending,
            string reason)
        {
            lock (_resumeDispatchLifetimeGate)
            {
                lock (pending.DispatchGate)
                {
                    if (!_pendingResumeSeeks.TryGetValue(key, out var current)
                        || current.Generation != pending.Generation
                        || !ReferenceEquals(current.DispatchGate, pending.DispatchGate))
                    {
                        return;
                    }

                    _resumeSeekTerminals[key] = new ResumeSeekTerminal(
                        pending.UserId,
                        DateTime.UtcNow,
                        Active: true,
                        reason);
                    RemovePendingResumeSeek(key, current);
                }
            }
        }

        private void RetireResumeSeekTerminal(string key, string? userId, string reason)
        {
            if (_resumeSeekTerminals.TryGetValue(key, out var current)
                && string.Equals(current.UserId, userId, StringComparison.Ordinal))
            {
                _resumeSeekTerminals.TryUpdate(
                    key,
                    current with { UpdatedUtc = DateTime.UtcNow, Active = false, Reason = reason },
                    current);
            }
        }

        private void RetireOtherResumeSeekTerminals(string sessionId, string exceptKey, string reason)
        {
            var prefix = sessionId + "|";
            foreach (var terminal in _resumeSeekTerminals)
            {
                if (terminal.Key.StartsWith(prefix, StringComparison.Ordinal)
                    && !string.Equals(terminal.Key, exceptKey, StringComparison.Ordinal))
                {
                    RetireResumeSeekTerminal(terminal.Key, terminal.Value.UserId, reason);
                }
            }
        }

        private void CleanupResumeSeekTerminals()
        {
            var now = DateTime.UtcNow;
            HashSet<string>? liveSessionIds = null;
            try
            {
                if (_sessionManager != null)
                {
                    liveSessionIds = _sessionManager.Sessions
                        .Where(session => !string.IsNullOrEmpty(session.Id))
                        .Select(session => session.Id)
                        .ToHashSet(StringComparer.Ordinal);
                }
            }
            catch
            {
                // Do not retire active playback identities when the session
                // snapshot itself is unavailable.
            }

            // A fallback that never receives another Progress callback still
            // needs bounded housekeeping. Preserve its terminal latch for a
            // live playback, but let the terminal pass below retire it when
            // the owning session has disappeared.
            foreach (var pendingEntry in _pendingResumeSeeks)
            {
                var pending = pendingEntry.Value;
                var sessionDisappeared = liveSessionIds != null
                    && !liveSessionIds.Contains(pending.SessionId);
                if (now >= pending.ExpiresUtc || sessionDisappeared)
                {
                    TerminalizePendingResumeSeek(
                        pendingEntry.Key,
                        pending,
                        sessionDisappeared ? "session disappeared" : "fallback window expired");
                }
            }

            foreach (var terminal in _resumeSeekTerminals)
            {
                var sessionIdEnd = terminal.Key.IndexOf('|');
                var terminalSessionId = sessionIdEnd >= 0
                    ? terminal.Key.Substring(0, sessionIdEnd)
                    : string.Empty;
                if (terminal.Value.Active
                    && liveSessionIds != null
                    && !liveSessionIds.Contains(terminalSessionId))
                {
                    _resumeSeekTerminals.TryUpdate(
                        terminal.Key,
                        terminal.Value with
                        {
                            UpdatedUtc = now,
                            Active = false,
                            Reason = "session disappeared"
                        },
                        terminal.Value);
                    continue;
                }

                if (!terminal.Value.Active
                    && now - terminal.Value.UpdatedUtc >= ResumeSeekRetiredTtl)
                    _resumeSeekTerminals.TryRemove(terminal.Key, out _);
            }
        }

        private void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
        {
            lock (_resumeDispatchLifetimeGate)
            {
                if (!IsDisposingOrDisposed())
                    OnPlaybackProgressCore(sender, e);
            }
        }

        private void OnPlaybackProgressCore(object? sender, PlaybackProgressEventArgs e)
        {
            try
            {
                var item = e.Item;
                var session = e.Session;
                if (item == null)
                    return;

                var videoId = YouTubeImageProvider.TryGetVideoId(item);
                var key = GetResumeSeekKey(e, item);
                if (session != null
                    && !string.IsNullOrEmpty(session.Id)
                    && HasOtherActiveResumePlayback(session.Id, key))
                {
                    // An out-of-order progress event from the old play session
                    // must not write its position over the current playback.
                    return;
                }
                var hasPendingSeek = _pendingResumeSeeks.TryGetValue(key, out var pending);
                var currentTicks = GetPlaybackPositionTicks(e.PlaybackPositionTicks, session);
                var now = DateTime.UtcNow;

                if (session != null && session.AdditionalUsers?.Length is not > 0 && !string.IsNullOrEmpty(videoId)
                    && !IsYouTubeLiveItem(item))
                    PersonalYouTubeJobs.Current?.Remote?.History?.Shared(session.UserId, e.PlaySessionId, videoId,
                        item.RunTimeTicks.GetValueOrDefault(), YouTubeHistory.Event.Progress, e.PlaybackPositionTicks,
                        IsPlaybackPaused(e, session));

                if (hasPendingSeek && pending != null && IsPlaybackPaused(e, session))
                {
                    // A deliberate pause is not a failed native resume. Do not
                    // let a delayed task seek after the user has paused.
                    TerminalizePendingResumeSeek(key, pending, "paused");
                    _resumeTrackingFloorsBySession.TryRemove(pending.SessionId, out _);
                    hasPendingSeek = false;
                    pending = null;
                }

                if (!string.IsNullOrEmpty(videoId))
                {
                    if (IsYouTubeLiveItem(item))
                    {
                        _checkpoints.Remove(session?.UserId, videoId);
                        if (hasPendingSeek && pending != null)
                        {
                            RemovePendingResumeSeek(key, pending);
                        }
                        return;
                    }
                }

                if (hasPendingSeek && pending != null)
                {
                    var rawProgressTicks = e.PlaybackPositionTicks;
                    var confirmed = pending.RequiresObservedProgress
                        ? IsFireTvRawPositionConfirmed(pending, rawProgressTicks)
                        : currentTicks >= ResumeSeekMinimumTicks
                          && currentTicks >= pending.PositionTicks - ResumeSeekEndGuardTicks
                          && (!pending.RequiresObservedProgress
                              || rawProgressTicks.HasValue
                                 && rawProgressTicks.Value >= ResumeSeekMinimumTicks
                                 && rawProgressTicks.Value >= pending.PositionTicks - ResumeSeekEndGuardTicks);
                    if (confirmed)
                    {
                        // Confirmation is deliberately based on the raw event,
                        // never on a stale session-level position. Only this
                        // proof releases the protected checkpoint normally.
                        TerminalizePendingResumeSeek(key, pending, "confirmed");
                        _resumeTrackingFloorsBySession.TryRemove(pending.SessionId, out _);
                        PluginLog.Write($"[YT] Resume seek confirmed for {pending.VideoId} at {(pending.IsFireTvFallback ? "raw" : "reported")} position {(pending.IsFireTvFallback ? rawProgressTicks!.Value : currentTicks)} ticks.");
                        hasPendingSeek = false;
                        pending = null;
                    }
                    else if (pending.RequiresObservedProgress)
                    {
                        if (IsReportedManualSeek(e, out var seeksToBeginning))
                        {
                            if (seeksToBeginning)
                                currentTicks = 0;
                            CancelPendingResumeSeekForManualPosition(
                                key,
                                pending,
                                "reported seek event",
                                clearResumeCheckpoint: seeksToBeginning);
                            hasPendingSeek = false;
                            pending = null;
                        }
                        else
                        {
                            var observed = ObserveFireTvFallbackProgress(
                                pending,
                                rawProgressTicks,
                                now,
                                out var manualDiscontinuity);
                            if (manualDiscontinuity)
                            {
                                if (rawProgressTicks == 0)
                                    currentTicks = 0;
                                CancelPendingResumeSeekForManualPosition(key, pending, "progress discontinuity");
                                hasPendingSeek = false;
                                pending = null;
                            }
                            else if (TryUpdatePendingResumeSeek(key, pending, observed))
                            {
                                pending = observed;
                            }
                            else
                            {
                                return;
                            }
                        }
                    }
                }

                // While a raw-progress fallback is pending, retain the prior checkpoint
                // rather than saving a beginning/ad position as a fabricated
                // successful resume. Emby also updates user data independently,
                // so reassert the protected point without tracking raw progress.
                if (!hasPendingSeek || pending == null || !pending.RequiresObservedProgress)
                {
                    if (!string.IsNullOrEmpty(videoId))
                    {
                        if (CanTrackPlaybackPosition(session?.Id, currentTicks))
                        {
                            var runtimeTicksForCheckpoint = item.RunTimeTicks.GetValueOrDefault();
                            _checkpoints.Track(
                                session?.UserId,
                                videoId,
                                currentTicks,
                                runtimeTicksForCheckpoint);
                            SaveNativeResumePosition(
                                item,
                                session,
                                currentTicks,
                                UserDataSaveReason.PlaybackProgress);
                        }
                        else
                        {
                            RestoreProtectedNativeResumePosition(item, session, videoId);
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(videoId))
                {
                    RestoreProtectedNativeResumePosition(item, session, videoId);
                }

                if (!hasPendingSeek || pending == null)
                    return;

                // This merely gives the guarded dispatcher an opportunity. Its
                // observation/attempt checks reject stale data and timer-only
                // retries, so no command is sent without fresh raw progress.
                SchedulePendingResumeSeek(key, pending.Generation, TimeSpan.Zero, "progress");
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] PlaybackProgress resume hook failed: {ex.Message}");
            }
        }

        private bool CanTrackPlaybackPosition(string? sessionId, long positionTicks)
        {
            if (positionTicks < ResumeSeekMinimumTicks)
                return false;

            if (string.IsNullOrEmpty(sessionId)
                || !_resumeTrackingFloorsBySession.TryGetValue(sessionId, out var floorTicks))
            {
                return true;
            }

            if (positionTicks >= floorTicks)
            {
                _resumeTrackingFloorsBySession.TryRemove(sessionId, out _);
                return true;
            }

            return false;
        }

        private static string GetResumeSeekKey(PlaybackProgressEventArgs e, BaseItem item)
        {
            var sessionId = e.Session?.Id ?? string.Empty;
            var userId = e.Session?.UserId ?? string.Empty;
            var playSessionId = e.PlaySessionId ?? string.Empty;
            return GetResumeSeekKey(sessionId, userId, playSessionId, item.InternalId);
        }

        private static string GetResumeSeekKey(
            string? sessionId,
            string? userId,
            string? playSessionId,
            long itemId) =>
            $"{sessionId ?? string.Empty}|{userId ?? string.Empty}|{playSessionId ?? string.Empty}|{itemId}";

        private long GetPlaybackPositionTicks(long? eventPositionTicks, object? session)
        {
            var positionTicks = eventPositionTicks.GetValueOrDefault();
            if (positionTicks > 0)
                return positionTicks;

            var sessionId = GetSessionId(session);
            if (!string.IsNullOrEmpty(sessionId)
                && TryGetSessionPositionTicks(sessionId, out var sessionPositionTicks)
                && sessionPositionTicks > 0)
            {
                return sessionPositionTicks;
            }

            return 0;
        }

        private static bool IsReportedManualSeek(
            PlaybackProgressEventArgs e,
            out bool seeksToBeginning)
        {
            var seekPosition = GetLongProperty(e, "SeekPositionTicks");
            seeksToBeginning = seekPosition.HasValue
                               && seekPosition.Value < ResumeSeekMinimumTicks;
            return seekPosition.HasValue;
        }

        private static long? GetLongProperty(object? source, string name)
        {
            try
            {
                var value = source?.GetType()
                    .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                    ?.GetValue(source);
                return value switch
                {
                    long longValue => longValue,
                    int intValue => intValue,
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private void CancelPendingResumeSeekForManualPosition(
            string key,
            PendingResumeSeek pending,
            string reason,
            bool clearResumeCheckpoint = false)
        {
            TerminalizePendingResumeSeek(key, pending, reason);
            _resumeTrackingFloorsBySession.TryRemove(pending.SessionId, out _);
            if (clearResumeCheckpoint)
                _checkpoints.Remove(pending.UserId, pending.VideoId);
            PluginLog.Write($"[YT] Resume seek cancelled for {pending.VideoId}; {reason} keeps the client position authoritative.");
        }

        private bool HasPendingObservedResumeSeek(string? sessionId, long itemId)
        {
            if (string.IsNullOrEmpty(sessionId))
                return false;

            return _pendingResumeSeeks.Values.Any(pending =>
                pending.RequiresObservedProgress
                && pending.ItemId == itemId
                && string.Equals(pending.SessionId, sessionId, StringComparison.Ordinal));
        }

        private static bool IsPlaybackPaused(PlaybackProgressEventArgs e, SessionInfo? session)
        {
            if (GetBooleanProperty(e, "IsPaused"))
                return true;

            var playState = session?.GetType()
                .GetProperty("PlayState", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(session);
            return GetBooleanProperty(playState, "IsPaused");
        }

        private static bool GetBooleanProperty(object? source, string name)
        {
            try
            {
                return source?.GetType()
                    .GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                    ?.GetValue(source) is bool value
                    && value;
            }
            catch
            {
                return false;
            }
        }

        private bool IsDisposingOrDisposed() =>
            Volatile.Read(ref _disposed) != 0 || _lifetimeToken.IsCancellationRequested;

        private void SchedulePendingResumeSeek(string key, long generation, TimeSpan delay, string reason)
        {
            var cancellationToken = _lifetimeToken;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                    if (IsDisposingOrDisposed())
                        return;

                    await TrySendPendingResumeSeekAsync(key, generation, reason).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Plugin unload cancels delayed fallback work.
                }
                catch (Exception ex)
                {
                    PluginLog.Write($"[YT] Resume seek retry task failed: {ex.Message}");
                }
            });
        }

        private async Task TrySendPendingResumeSeekAsync(string key, long generation, string reason)
        {
            if (_sessionManager == null || IsDisposingOrDisposed())
                return;

            if (!_pendingResumeSeeks.TryGetValue(key, out var pending)
                || pending.Generation != generation)
                return;

            var dispatchTask = TryReserveAndBeginResumeSeek(key, generation, pending, out var reserved);
            if (dispatchTask == null || reserved == null)
                return;

            try
            {
                await dispatchTask.ConfigureAwait(false);

                if (IsDisposingOrDisposed()
                    || !_pendingResumeSeeks.TryGetValue(key, out var current)
                    || current.Generation != reserved.Generation
                    || !ReferenceEquals(current.DispatchGate, reserved.DispatchGate))
                {
                    return;
                }

                PluginLog.Write($"[YT] Resume seek dispatched ({reason}, attempt {reserved.AttemptsSent}) for {reserved.VideoId} to {reserved.PositionTicks} ticks.");
            }
            catch (OperationCanceledException) when (IsDisposingOrDisposed())
            {
                // The plugin is unloading; do not report a cancelled command
                // as a failed resume attempt.
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Resume seek failed for {reserved.VideoId}: {ex.Message}");
            }
            finally
            {
                MarkResumeSeekDispatchComplete(key, reserved);
            }
        }

        private Task? TryReserveAndBeginResumeSeek(
            string key,
            long generation,
            PendingResumeSeek expected,
            out PendingResumeSeek? reserved)
        {
            reserved = null;
            lock (_resumeDispatchLifetimeGate)
            {
                lock (expected.DispatchGate)
                {
                    if (IsDisposingOrDisposed()
                        || !_pendingResumeSeeks.TryGetValue(key, out var pending)
                        || pending.Generation != generation
                        || !ReferenceEquals(pending.DispatchGate, expected.DispatchGate))
                        return null;

                    var now = DateTime.UtcNow;
                    if (!IsPendingSeekStillCurrent(pending))
                    {
                        TerminalizePendingResumeSeek(key, pending, "playback identity changed");
                        return null;
                    }

                    if (now >= pending.ExpiresUtc)
                    {
                        TerminalizePendingResumeSeek(key, pending, "fallback window expired");
                        PluginLog.Write($"[YT] Resume seek fallback window expired for {pending.VideoId} after {pending.AttemptsSent} dispatched attempts.");
                        return null;
                    }

                    // A scheduled continuation is only a chance to examine
                    // recent, raw client progress. It must never turn an old
                    // observation (or a still-running send) into a new seek.
                    if (pending.DispatchInFlight
                        || pending.RequiresObservedProgress
                           && (!pending.HasObservedProgress
                               || pending.ObservedProgressTicks < MinimumRawProgressForFallback(pending)
                               || pending.LastRawProgressUtc is not { } lastRawProgressUtc
                               || now - lastRawProgressUtc > ResumeSeekRawProgressFreshness
                               || now < pending.EarliestSeekUtc))
                    {
                        return null;
                    }

                    if (pending.IsFireTvFallback && !CanDispatchFireTvFallback(pending, now))
                        return null;

                    if (!pending.IsFireTvFallback
                        && pending.LastSeekUtc is { } lastSeekUtc
                        && now - lastSeekUtc < ResumeSeekPostSendGrace)
                        return null;

                    // SendMessageToSession can complete even when the playback
                    // client has no controller. Resolve an exact active route
                    // before spending a bounded fallback attempt.
                    if (!YouTubeSessionCommandRouter.TryResolve(
                            _sessionManager!,
                            pending.SessionId,
                            pending.UserId,
                            pending.ItemId,
                            "Playstate",
                            out var commandSessionId))
                    {
                        return null;
                    }

                    var inFlightKey = GetResumeSeekInFlightKey(pending);
                    if (!TryClaimResumeSeekAttempt(inFlightKey, now))
                        return null;

                    if (!pending.RequiresObservedProgress
                        && TryGetSessionPositionTicks(pending.SessionId, out var currentTicks)
                        && currentTicks >= ResumeSeekMinimumTicks
                        && currentTicks >= pending.PositionTicks - ResumeSeekEndGuardTicks)
                    {
                        RemovePendingResumeSeek(key, pending);
                        _resumeTrackingFloorsBySession.TryRemove(pending.SessionId, out _);
                        return null;
                    }

                    var maxAttempts = pending.IsFireTvFallback
                        ? FireTvResumeSeekMaxAttempts
                        : pending.SingleSeekAttempt ? 1 : ResumeSeekMaxAttempts;
                    if (pending.AttemptsSent >= maxAttempts)
                    {
                        TerminalizePendingResumeSeek(key, pending, "attempt budget exhausted");
                        PluginLog.Write($"[YT] Resume seek gave up for {pending.VideoId}; player stayed before the resume point after {pending.AttemptsSent} attempts.");
                        return null;
                    }

                    // Count immediately before the synchronous command
                    // invocation. Progress updates share this gate, so they
                    // cannot consume the sole attempt between validation and
                    // dispatch; they may still update freely before this point.
                    reserved = pending with
                    {
                        AttemptsSent = pending.AttemptsSent + 1,
                        LastSeekUtc = now,
                        DispatchInFlight = true
                    };
                    if (!_pendingResumeSeeks.TryUpdate(key, reserved, pending))
                    {
                        return null;
                    }

                    if (IsDisposingOrDisposed() || !IsPendingSeekStillCurrent(reserved))
                    {
                        RemovePendingResumeSeek(key, reserved);
                        return null;
                    }

                    PluginLog.Write($"[YT] Resume seek transport routedToCompanion={!string.Equals(commandSessionId, pending.SessionId, StringComparison.Ordinal)}.");
                    return SendSeekCommandAsync(reserved, commandSessionId);
                }
            }
        }

        private static string GetResumeSeekInFlightKey(PendingResumeSeek pending) =>
            $"{pending.Key}|{pending.Generation}|{pending.PositionTicks}";

        private void RemovePendingResumeSeek(string key, PendingResumeSeek pending)
        {
            lock (pending.DispatchGate)
            {
                if (_pendingResumeSeeks.TryGetValue(key, out var current)
                    && current.Generation == pending.Generation
                    && ReferenceEquals(current.DispatchGate, pending.DispatchGate)
                    && _pendingResumeSeeks.TryRemove(
                        new KeyValuePair<string, PendingResumeSeek>(key, current)))
                {
                    _resumeSeeksInFlight.TryRemove(GetResumeSeekInFlightKey(pending), out _);
                }
            }
        }

        private void MarkResumeSeekDispatchComplete(string key, PendingResumeSeek reserved)
        {
            lock (reserved.DispatchGate)
            {
                if (_pendingResumeSeeks.TryGetValue(key, out var current)
                    && current.Generation == reserved.Generation
                    && ReferenceEquals(current.DispatchGate, reserved.DispatchGate)
                    && current.DispatchInFlight)
                {
                    _pendingResumeSeeks.TryUpdate(
                        key,
                        current with { DispatchInFlight = false },
                        current);
                }
            }
        }

        private bool TryUpdatePendingResumeSeek(
            string key,
            PendingResumeSeek expected,
            PendingResumeSeek updated)
        {
            lock (expected.DispatchGate)
            {
                if (!_pendingResumeSeeks.TryGetValue(key, out var current)
                    || current.Generation != expected.Generation
                    || !ReferenceEquals(current.DispatchGate, expected.DispatchGate)
                    || !Equals(current, expected))
                {
                    return false;
                }

                return _pendingResumeSeeks.TryUpdate(key, updated, current);
            }
        }

        private bool TryClaimResumeSeekAttempt(string inFlightKey, DateTime now)
        {
            while (true)
            {
                if (_resumeSeeksInFlight.TryGetValue(inFlightKey, out var lastAttempt))
                {
                    if (now - lastAttempt < ResumeSeekRetryDelay)
                        return false;

                    if (_resumeSeeksInFlight.TryUpdate(inFlightKey, now, lastAttempt))
                        return true;

                    continue;
                }

                if (_resumeSeeksInFlight.TryAdd(inFlightKey, now))
                    return true;
            }
        }

        private async Task SendSeekCommandAsync(PendingResumeSeek pending, string commandSessionId)
        {
            if (_sessionManager == null || IsDisposingOrDisposed())
                return;

            var request = new PlaystateRequest
            {
                Command = PlaystateCommand.Seek,
                SeekPositionTicks = pending.PositionTicks,
                ControllingUserId = pending.UserId
            };

            await _sessionManager.SendPlaystateCommand(
                    pending.SessionId,
                    commandSessionId,
                    request,
                    _lifetimeToken)
                .ConfigureAwait(false);
        }

        // Cache the PropertyInfo per session type so we don't pay reflection
        // cost on every retry. Some Emby builds expose the property on a
        // derived type, so keyed by runtime Type is safest.
        private static readonly ConcurrentDictionary<Type, PropertyInfo?> _sessionPositionPropertyCache = new();

        private bool TryGetSessionPositionTicks(string sessionId, out long positionTicks)
        {
            positionTicks = 0;

            try
            {
                var session = _sessionManager?.Sessions
                    .FirstOrDefault(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));
                if (session == null)
                    return false;

                var prop = _sessionPositionPropertyCache.GetOrAdd(
                    session.GetType(),
                    t => t.GetProperty("PlaybackPositionTicks", BindingFlags.Instance | BindingFlags.Public));
                if (prop?.GetValue(session) is long longValue)
                {
                    positionTicks = longValue;
                    return true;
                }
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Resume seek session-position check failed: {ex.Message}");
            }

            return false;
        }

        private void SaveNativeResumePosition(
            BaseItem item,
            SessionInfo? session,
            long positionTicks,
            UserDataSaveReason reason)
        {
            if (_userDataManager == null
                || session == null
                || session.UserInternalId <= 0
                || positionTicks < ResumeSeekMinimumTicks)
            {
                return;
            }

            try
            {
                var data = _userDataManager.GetUserData(session.UserInternalId, item);
                if (data == null)
                    return;

                var playedToCompletion = _userDataManager.UpdatePlayState(item, data, positionTicks);
                if (!playedToCompletion && data.PlaybackPositionTicks <= 0)
                    data.PlaybackPositionTicks = positionTicks;

                _userDataManager.SaveUserData(
                    session.UserInternalId,
                    item,
                    data,
                    playedToCompletion ? UserDataSaveReason.PlaybackFinished : reason,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] Native resume position save failed: {ex.Message}");
            }
        }

        private void RestoreProtectedNativeResumePosition(BaseItem item, SessionInfo? session, string videoId)
        {
            if (session == null || session.UserInternalId <= 0)
                return;

            var positionTicks = 0L;
            if (_checkpoints.TryGet(session.UserId, videoId, out var checkpoint))
            {
                positionTicks = checkpoint.PositionTicks;
            }
            else if (_resumeTrackingFloorsBySession.TryGetValue(session.Id, out var floorTicks))
            {
                positionTicks = floorTicks + ResumeSeekEndGuardTicks;
            }

            if (positionTicks >= ResumeSeekMinimumTicks)
            {
                SaveNativeResumePosition(
                    item,
                    session,
                    positionTicks,
                    UserDataSaveReason.PlaybackProgress);
            }
        }

        private static string? GetSessionId(object? session) =>
            GetStringProperty(session, "Id");

        private static string GetStringProperty(object? source, string name) =>
            source == null ? string.Empty : PlaybackProperties.GetStringProperty(source, name) ?? string.Empty;

        private static bool ShouldSuppressServerSideResumeSeek(SessionInfo session)
            => IsLikelyLgOrWebOsSession(session);

        private static bool IsLikelyFireTvOrAndroidTvSession(SessionInfo session) =>
            DeviceClassifier.IsFireTvOrAndroidTv(GetStringProperty(session, "Client"),
                GetStringProperty(session, "DeviceName"), GetStringProperty(session, "UserAgent"));

        private static bool IsLikelyLgOrWebOsSession(SessionInfo session) =>
            DeviceClassifier.IsLgOrWebOs(GetStringProperty(session, "Client"),
                GetStringProperty(session, "DeviceName"), GetStringProperty(session, "UserAgent"));

        private static bool IsYouTubeLiveItem(BaseItem item) =>
            !string.IsNullOrEmpty(item.ExternalId)
            && item.ExternalId.StartsWith("LIVE_", StringComparison.Ordinal);

        private bool IsPendingSeekStillCurrent(PendingResumeSeek pending)
            => IsSessionStillOnItem(
                pending.SessionId,
                pending.UserId,
                pending.PlaySessionId,
                pending.ItemId,
                "resume seek");

        private bool IsSessionStillOnItem(
            string sessionId,
            string? userId,
            string playSessionId,
            long itemId,
            string logContext)
        {
            try
            {
                var session = _sessionManager?.Sessions
                    .FirstOrDefault(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));

                if (session == null)
                    return false;

                if (string.IsNullOrEmpty(playSessionId)
                    || !string.Equals(session.UserId, userId, StringComparison.Ordinal)
                    || IsSessionPaused(session))
                {
                    return false;
                }

                // SessionInfo does not expose PlaySessionId on every supported
                // Emby build. When it does, require an exact match; otherwise
                // the immutable pending generation and the Start/Stop cleanup
                // remain the authority for the event's explicit PlaySessionId.
                var currentPlaySessionId = GetCurrentPlaySessionId(session);
                if (!string.IsNullOrEmpty(currentPlaySessionId)
                    && !string.Equals(currentPlaySessionId, playSessionId, StringComparison.Ordinal))
                {
                    return false;
                }

                var nowPlaying = session.FullNowPlayingItem;
                if (nowPlaying != null)
                    return itemId <= 0 || nowPlaying.InternalId == itemId;

                // Some session DTOs only expose the public item id.
                var dtoId = session.NowPlayingItem?.Id;
                if (itemId <= 0)
                    return !string.IsNullOrEmpty(dtoId);

                return long.TryParse(dtoId, out var parsedId) && parsedId == itemId;
            }
            catch (Exception ex)
            {
                PluginLog.Write($"[YT] YouTube {logContext} current-item check failed: {ex.Message}");
                return false;
            }
        }

        private static string GetCurrentPlaySessionId(SessionInfo session)
        {
            var playSessionId = GetStringProperty(session, "PlaySessionId");
            if (!string.IsNullOrEmpty(playSessionId))
                return playSessionId;

            var playState = session.GetType()
                .GetProperty("PlayState", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(session);
            return GetStringProperty(playState, "PlaySessionId");
        }

        private static bool IsSessionPaused(SessionInfo session)
        {
            var playState = session.GetType()
                .GetProperty("PlayState", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(session);
            return GetBooleanProperty(playState, "IsPaused");
        }
    }
}
