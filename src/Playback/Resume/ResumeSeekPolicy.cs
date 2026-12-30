namespace Emby.YouTubePlugin
{
    internal static class ResumeSeekPolicy
    {
        internal const long ResumeSeekMinimumTicks = TimeSpan.TicksPerSecond * 5;
        // This is a readiness signal, not a resume position. Fire TV can
        // expose a genuine content timeline around one second before it reaches
        // the five-second threshold used for durable resume/checkpoint data.
        internal const long FireTvFallbackReadyTicks = TimeSpan.TicksPerSecond;
        internal const long ResumeSeekEndGuardTicks = TimeSpan.TicksPerSecond * 10;
        internal static readonly TimeSpan ResumeSeekRawProgressFreshness = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan FireTvManualSeekTolerance = TimeSpan.FromSeconds(8);
        // A native Fire TV seek is disruptive when it lands late. Its primary
        // URL start remains first; this guarded fallback is intentionally a
        // single recovery attempt for one exact playback identity.
        internal const int FireTvResumeSeekMaxAttempts = 1;

        internal sealed record PendingResumeSeek(
            string Key,
            string SessionId,
            string? UserId,
            string VideoId,
            long ItemId,
            long PositionTicks,
            long RuntimeTicks,
            bool SingleSeekAttempt,
            bool IsFireTvFallback,
            bool RequiresObservedProgress,
            long Generation,
            string PlaySessionId,
            ResumeSeekDispatchGate DispatchGate,
            DateTime EarliestSeekUtc,
            DateTime ExpiresUtc,
            bool HasObservedProgress,
            long ObservedProgressTicks,
            DateTime? FirstObservedProgressUtc,
            long LastRawProgressTicks,
            DateTime? LastRawProgressUtc,
            long ProgressSequence,
            int AttemptsSent,
            DateTime? LastSeekUtc,
            bool DispatchInFlight);

        internal sealed class ResumeSeekDispatchGate
        {
        }

        private static bool HasUsableFireTvFallbackProgress(
            PendingResumeSeek pending,
            long rawProgressTicks)
        {
            // A real VOD timeline keeps a fallback out of live/unknown-length
            // sources. A positive raw progress report avoids treating a stale
            // session-level value as evidence that the native player is ready.
            return pending.RuntimeTicks > 0
                   && pending.RuntimeTicks - pending.PositionTicks >= ResumeSeekEndGuardTicks
                   && rawProgressTicks >= MinimumRawProgressForFallback(pending)
                   && rawProgressTicks < pending.PositionTicks - ResumeSeekEndGuardTicks
                   && rawProgressTicks < pending.RuntimeTicks - ResumeSeekEndGuardTicks;
        }

        internal static long MinimumRawProgressForFallback(PendingResumeSeek pending) =>
            pending.IsFireTvFallback
                ? FireTvFallbackReadyTicks
                : ResumeSeekMinimumTicks;

        // Pure progress bookkeeping: callers supply the clock so the eligibility
        // rules can be checked without a timer or session-position inference.
        internal static PendingResumeSeek ObserveFireTvFallbackProgress(
            PendingResumeSeek pending,
            long? rawProgressTicks,
            DateTime now,
            out bool manualDiscontinuity)
        {
            manualDiscontinuity = false;
            if (!rawProgressTicks.HasValue)
            {
                return pending with
                {
                    HasObservedProgress = false,
                    ObservedProgressTicks = 0,
                    FirstObservedProgressUtc = null
                };
            }

            var raw = rawProgressTicks.Value;
            if (raw <= 0)
            {
                // A zero report after a dispatched fallback is ambiguous:
                // it can be a user rewind or a native-player/ad reset. Stop
                // automatic seeks either way, but let the caller preserve
                // the known-good checkpoint unless the event explicitly
                // identifies a seek to the beginning.
                manualDiscontinuity = raw == 0
                                      && pending.AttemptsSent > 0
                                      && pending.LastRawProgressTicks > 0;
                return pending with
                {
                    HasObservedProgress = false,
                    ObservedProgressTicks = 0,
                    FirstObservedProgressUtc = null
                };
            }

            if (!HasUsableFireTvFallbackProgress(pending, raw))
            {
                return pending with
                {
                    HasObservedProgress = false,
                    ObservedProgressTicks = 0,
                    FirstObservedProgressUtc = null
                };
            }

            if (pending.LastRawProgressTicks > 0 && pending.LastRawProgressUtc is { } previousUtc)
            {
                if (raw < pending.LastRawProgressTicks)
                {
                    // Before dispatch, a backwards report only revokes
                    // readiness. Afterwards it is safer to preserve a user
                    // chosen position than to seek over it.
                    manualDiscontinuity = pending.AttemptsSent > 0;
                    return pending with
                    {
                        HasObservedProgress = false,
                        ObservedProgressTicks = 0,
                        FirstObservedProgressUtc = null,
                        LastRawProgressTicks = raw,
                        LastRawProgressUtc = now
                    };
                }

                var elapsedTicks = Math.Max(0, (now - previousUtc).Ticks);
                var progressDelta = raw - pending.LastRawProgressTicks;
                var isNearIntendedPosition = raw >= pending.PositionTicks - ResumeSeekEndGuardTicks;
                if (!isNearIntendedPosition
                    && progressDelta > elapsedTicks + FireTvManualSeekTolerance.Ticks)
                {
                    manualDiscontinuity = true;
                    return pending;
                }
            }

            if (pending.LastRawProgressTicks <= 0)
            {
                return pending with
                {
                    HasObservedProgress = true,
                    ObservedProgressTicks = raw,
                    FirstObservedProgressUtc = now,
                    LastRawProgressTicks = raw,
                    LastRawProgressUtc = now,
                    ProgressSequence = pending.ProgressSequence + 1
                };
            }

            if (raw <= pending.LastRawProgressTicks)
            {
                return pending with
                {
                    ObservedProgressTicks = raw,
                    LastRawProgressUtc = now
                };
            }

            var firstObservedUtc = pending.FirstObservedProgressUtc ?? now;
            var progressSequence = pending.ProgressSequence + 1;
            return pending with
            {
                HasObservedProgress = true,
                ObservedProgressTicks = raw,
                FirstObservedProgressUtc = firstObservedUtc,
                LastRawProgressTicks = raw,
                LastRawProgressUtc = now,
                ProgressSequence = progressSequence
            };
        }

        internal static bool CanDispatchFireTvFallback(
            PendingResumeSeek pending,
            DateTime now)
        {
            if (!pending.IsFireTvFallback
                || pending.DispatchInFlight
                || now >= pending.ExpiresUtc
                || pending.AttemptsSent >= FireTvResumeSeekMaxAttempts
                || !pending.HasObservedProgress
                || pending.ObservedProgressTicks < FireTvFallbackReadyTicks
                || pending.LastRawProgressUtc is not { } lastRawProgressUtc
                || now - lastRawProgressUtc > ResumeSeekRawProgressFreshness
                || now < pending.EarliestSeekUtc)
            {
                return false;
            }

            return pending.AttemptsSent == 0;
        }

        internal static bool IsFireTvRawPositionConfirmed(
            PendingResumeSeek pending,
            long? rawProgressTicks) =>
            rawProgressTicks.HasValue
            && rawProgressTicks.Value >= ResumeSeekMinimumTicks
            && rawProgressTicks.Value >= pending.PositionTicks - ResumeSeekEndGuardTicks;
    }
}
