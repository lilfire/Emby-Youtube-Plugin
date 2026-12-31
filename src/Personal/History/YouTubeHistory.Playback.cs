using Profile = Emby.YouTubePlugin.PersonalYouTubeStore.Prepared;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    internal enum Event { Start, Progress, Stop }
    internal readonly record struct Sample(string PlayId, Event Kind, long? Ticks, bool Paused);
    private readonly record struct Segment(long From, long To, bool Paused, bool Finished, DateTimeOffset At);
    private sealed class Playback
    {
        internal readonly Profile Profile;
        internal readonly string Video, Cpn = Nonce();
        internal readonly string? Channel, Node;
        internal readonly long Duration;
        internal Uri? Watchtime;
        internal string? LastDiagnostic;
        internal DateTimeOffset StartTime, Last, Flushed;
        internal long From, Position;
        internal int Pending;
        internal bool Started, Paused, Played;
        internal Task Tail = Task.CompletedTask;

        internal Playback(Profile profile, string video, long duration, string? channel, string? node, DateTimeOffset now)
        {
            Profile = profile; Video = video; Duration = duration;
            Channel = channel; Node = node; Last = now;
        }
    }

    private readonly object _sync = new();
    private readonly Dictionary<(Guid Owner, string Id), Playback> _sessions = new();
    private static bool VideoId(string video) => video is { Length: 11 }
        && video.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    private void Forget(Guid owner)
    {
        lock (_sync)
            foreach (var key in _sessions.Keys.Where(k => k.Owner == owner).ToArray()) _sessions.Remove(key);
    }

    private bool Active(Guid owner, string video)
    {
        lock (_sync)
            return _sessions.Values.Any(s => s.Profile.OwnerUserId == owner && s.Video == video && s.Started
                && DateTimeOffset.UtcNow - s.Last < TimeSpan.FromMinutes(5));
    }

    // Only an authorized PlaybackInfo response can bind a virtual item to a
    // play session. Never accept a YouTube ID, channel or duration from reports.
    internal void Issue(Profile profile, string playId, string video, long duration, string? channel = null, string? node = null)
    {
        if (!CanTrack || !CanUse(profile) || profile.HistoryLink == Guid.Empty || duration <= 0 || !VideoId(video)
            || (node == null) != (channel == null)
            || node != null && (!PersonalYouTubeRemote.Virtual(node) || !profile.Channels.Contains(channel))
            || string.IsNullOrEmpty(playId) || playId.Length > 128) return;
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            foreach (var pair in _sessions.Where(p => now - p.Value.Last >
                TimeSpan.FromMinutes(p.Value.Started ? 120 : 10)).ToArray()) _sessions.Remove(pair.Key);
            if (_sessions.Count < 512)
                _sessions.TryAdd((profile.OwnerUserId, playId), new(profile, video, duration, channel, node, now));
        }
    }

    internal void Shared(string? userId, string? playId, string video, long duration, Event kind, long? ticks, bool paused = false)
    {
        if (!CanTrack || string.IsNullOrEmpty(playId) || !Guid.TryParse(userId, out var owner)) return;
        try
        {
            if (kind == Event.Start)
            {
                if (_store.Read(owner).HistoryLink == Guid.Empty) return;
                Issue(_store.Prepare(owner), playId, video, duration);
            }
            Observe(owner, null, new(playId, kind, ticks, paused), DateTimeOffset.UtcNow, video);
        }
        catch (Exception) { /* Optional tracking must never interrupt native playback. */ }
    }

    internal Task Observe(Guid owner, string? node, Sample sample, DateTimeOffset now, string? sharedVideo = null)
    {
        lock (_sync)
        {
            var key = (owner, sample.PlayId);
            if (_shutdown.IsCancellationRequested || !_sessions.TryGetValue(key, out var session)
                || session.Node != node || node == null && session.Video != sharedVideo) return Task.CompletedTask;
            var position = sample.Ticks is >= 0 && sample.Ticks <= session.Duration && !(sample.Kind == Event.Stop && sample.Ticks == 0)
                ? sample.Ticks.Value : session.Position;
            if (sample.Kind == Event.Start)
            {
                if (session.Started || now - session.Last > TimeSpan.FromMinutes(10)) return session.Tail;
                Protect(owner, session.Video);
                session.Started = true;
                session.StartTime = session.Last = session.Flushed = now;
                session.Position = session.From = position;
                session.Paused = sample.Paused;
                return session.Tail;
            }
            if (!session.Started || now < session.Last) return session.Tail;
            var stop = sample.Kind == Event.Stop;
            if (stop) { Protect(owner, session.Video); _sessions.Remove(key); }
            var elapsed = now - session.Last;
            var advance = position - session.Position;
            // Allow normal playback rates and timestamp jitter. Do not turn
            // a seek, rewind or a long gap in events into watched seconds.
            var seek = advance < 0 || elapsed.TotalMinutes > 2
                || advance > (session.Paused ? 0 : elapsed.Ticks * 3) + TimeSpan.TicksPerSecond * 2;
            var pause = sample.Paused && !session.Paused;
            session.Last = now;
            session.Paused = sample.Paused;
            if (!seek) session.Position = position;
            if (seek || pause || stop || now - session.Flushed >= TimeSpan.FromSeconds(15))
            {
                var moved = session.Position > session.From;
                session.Played |= moved;
                if (moved || stop && session.Played && !seek)
                {
                    var part = new Segment(session.From, session.Position, pause || stop || seek,
                        stop && !seek && session.Position >= session.Duration * .95, now);
                    if (session.Pending < 4 || stop)
                    {
                        var prior = session.Tail;
                        session.Pending++;
                        session.Tail = Task.Run(async () =>
                        {
                            try
                            {
                                await prior.ConfigureAwait(false);
                                await FlushAsync(session, part).ConfigureAwait(false);
                            }
                            finally { lock (_sync) session.Pending--; }
                        });
                    }
                }
                session.Flushed = now;
                if (seek) session.Played = false;
                session.From = session.Position = position;
            }
            return session.Tail;
        }
    }

    private async Task FlushAsync(Playback session, Segment part)
    {
        var profile = session.Profile;
        var trace = new ReportTrace();
        try
        {
            if (!Valid(profile)) return;
            trace.Begin(ReportStep.SavePosition);
            if (session.Node != null && session.Channel != null
                && _store.SaveProgress(profile, session.Channel, session.Node, part.To, part.Finished, part.At))
                LocalChange(profile, new[] { session.Node });
            if (part.To <= part.From) return;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            await ReportAsync(session, part, trace, limit.Token).ConfigureAwait(false);
            LogReport(session, trace, null);
            trace.Begin(ReportStep.Confirm);
            if (Valid(profile) && _accounts.TryGetValue(profile.OwnerUserId, out var account))
            {
                lock (account)
                {
                    if (account.Link != profile.HistoryLink) return;
                    account.LastReport = new(profile.HistoryLink, session.Video, part.To);
                    account.Status = "Accepted";
                }
            }
        }
        catch (Exception error)
        {
            if (!_shutdown.IsCancellationRequested) LogReport(session, trace, error);
            session.Watchtime = null;
            if (_accounts.TryGetValue(profile.OwnerUserId, out var account) && account.Link == profile.HistoryLink
                && account.Status != "AuthFailed") account.Status = "ReportFailed";
        }
    }
}
