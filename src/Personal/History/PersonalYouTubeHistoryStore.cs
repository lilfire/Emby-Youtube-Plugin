namespace Emby.YouTubePlugin;

internal sealed partial class PersonalYouTubeStore
{
    // This summary belongs to the current link and channel selection. Old
    // profiles have no summary, even if recent positions were already saved.
    internal sealed record HistoryImport(DateTimeOffset Finished, int Pages, int Entries, int Matched);

    internal HistoryImport? LastImport(Prepared profile)
    {
        using var scope = _storage.Enter();
        return CurrentDocument(profile)?.Current.CompletedImport;
    }

    internal bool CompleteImport(Prepared profile, HistoryImport summary)
    {
        using var scope = _storage.Enter();
        if (profile.HistoryLink == Guid.Empty || CurrentDocument(profile) is not { } doc) return false;
        doc.Current.CompletedImport = summary;
        Replace(ProfilePath(profile.OwnerUserId), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc));
        return true;
    }

    private readonly DateTimeOffset _historyStarted = DateTimeOffset.UtcNow;
    internal sealed record VideoProgress(string Channel, long Position, int Count, DateTimeOffset Updated,
        bool Estimated, bool Manual = false, bool NeedsRead = false);

    // A previous instance cannot still be removing a video. In older profiles
    // an unsuccessful removal left a permanent manual zero-position marker.
    internal bool NeedsHistoryRead(VideoProgress? prior) => prior is { NeedsRead: true }
        || prior is { Manual: true, Count: 0, Position: 0 } && prior.Updated < _historyStarted;
    internal sealed record WatchData(Dictionary<string, HashSet<string>>? Marks, Dictionary<string, VideoProgress>? Progress);

    internal WatchData ReadWatch(Prepared snapshot)
    {
        using var scope = _storage.Enter();
        var generation = CurrentDocument(snapshot)?.Current;
        return new(generation?.PlayedVideos, generation?.Progress);
    }

    internal void EndManualChange(Prepared snapshot, string node, DateTimeOffset stamp, bool failed)
    {
        using var scope = _storage.Enter();
        var doc = CurrentDocument(snapshot);
        if (doc?.Current.Progress?.GetValueOrDefault(node) is not { Manual: true } prior
            || prior.Updated != stamp || (!failed && prior.Count != 0)) return;
        // Reject responses started before this outcome. A confirmed removal
        // keeps the normal propagation delay. A failure needs a fresh read.
        doc.Current.Progress[node] = prior with {
            Manual = false, Estimated = true, Updated = DateTimeOffset.UtcNow, NeedsRead = failed
        };
        Replace(ProfilePath(snapshot.OwnerUserId), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc));
    }

    internal View Link(Guid owner, long revision, string? refresh, CancellationToken token, OAuthClient? personal = null)
    {
        var profile = Read(owner);
        if (profile.Revision != revision || refresh == "") throw new InvalidOperationException();
        if (refresh == null && personal != null || refresh?.Length > 4096) throw new InvalidOperationException();
        var payload = personal == null ? refresh : personal.Pack(refresh!);
        return SaveCore(owner, revision, profile.Channels, payload, refresh == null, true, token,
            newLink: refresh == null ? Guid.Empty : Guid.NewGuid(), disconnect: refresh == null, personalOAuth: personal != null);
    }

    internal string RefreshSecret(Prepared snapshot)
    {
        using var scope = _storage.Enter();
        if (snapshot.HistoryLink == Guid.Empty || CurrentDocument(snapshot) is not { } doc)
            throw new InvalidOperationException();
        return Decrypt(doc) ?? throw new InvalidOperationException();
    }

    internal bool SaveProgress(Prepared snapshot, string channel, string node, long ticks, bool finished,
        DateTimeOffset observed, bool imported = false, bool estimated = false)
    {
        return SaveBatch(snapshot, new[] { new Checkpoint(channel, node, ticks, finished, estimated) }, observed, imported).Count != 0;
    }

    internal readonly record struct Checkpoint(string Channel, string Node, long Ticks, bool Finished, bool Estimated);

    // A whole history page costs at most one atomic profile write.
    internal List<string> SaveBatch(Prepared snapshot, IReadOnlyList<Checkpoint> updates, DateTimeOffset observed,
        bool imported = true, bool onlyMissing = false, bool restore = false)
    {
        var changed = new List<string>();
        if (snapshot.HistoryLink == Guid.Empty || updates.Count == 0) return changed;
        using var scope = _storage.Enter();
        if (CurrentDocument(snapshot) is not { } doc) return changed;
        var positions = doc.Current.Progress ??= new();
        bool Apply(Checkpoint point)
        {
            var (channel, node, ticks, finished, estimated) = point;
            if (!doc.Current.Channels.Contains(channel) || !PersonalYouTubeRemote.Virtual(node) || ticks < 0) return false;
            var prior = positions.GetValueOrDefault(node);
            var marked = doc.Current.PlayedVideos?.GetValueOrDefault(channel)?.Contains(node) == true;
            if (prior != null && prior.Updated >= observed) return false;
            var reconcile = imported && NeedsHistoryRead(prior);
            if (reconcile && restore) return false;
            if (!reconcile && onlyMissing && (prior != null || marked)) return false;
            if (imported && !reconcile)
            {
                // Pending changes and accepted manual completions still win.
                if (prior is { Manual: true }) return false;
                // A list percentage can fill a gap but must not erase precise local progress.
                if (prior is { Estimated: false } && estimated || prior == null && marked && !finished) return false;
                if (finished && marked && prior is { Position: 0 }) return false;
                // The service supplies no modification timestamp. A delayed echo
                // must not rewind a more advanced local checkpoint.
                if (prior != null && !finished && ticks < prior.Position) return false;
                if (prior != null && (prior.Position == ticks && marked == finished
                    || (prior.Position == 0 || estimated) && observed - prior.Updated < TimeSpan.FromSeconds(30))) return false;
            }
            if (reconcile && !finished && marked) doc.Current.PlayedVideos![channel].Remove(node);
            var count = reconcile ? 0 : prior?.Count ?? (marked ? 1 : 0);
            if (finished)
            {
                count = imported ? Math.Max(count, 1) : count == int.MaxValue ? count : count + 1;
                var channels = doc.Current.PlayedVideos ??= new();
                if (!channels.TryGetValue(channel, out var marks)) channels[channel] = marks = new();
                marks.Add(node);
            }
            positions[node] = new(channel, finished ? 0 : ticks, count, observed, estimated);
            if (positions.Count > 2000) positions.Remove(positions.MinBy(p => p.Value.Updated).Key);
            return true;
        }
        foreach (var update in updates)
            if (Apply(update)) changed.Add(update.Node);
        if (changed.Count == 0) return changed;
        Replace(ProfilePath(snapshot.OwnerUserId), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc));
        return changed;
    }
}
