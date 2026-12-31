using System.Collections.Concurrent;
using System.Text.Json;
using Profile = Emby.YouTubePlugin.PersonalYouTubeStore.Prepared;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

public sealed record HistorySyncView(string State, DateTimeOffset? LastSync, int Pages, int Entries,
    int Matched, int Videos, int Finished, int InProgress);

internal sealed partial class YouTubeHistory
{
    // Resume a bounded pass in memory. Never persist a continuation, raw
    // history or identifiers belonging to videos outside the user's library.
    private sealed class Walk
    {
        internal string? Next;
        internal readonly HashSet<string> Tokens = new();
        internal readonly HashSet<string> Matched = new();
        internal int Pages, Entries;
    }

    // A feed belongs to one profile revision. Only positions survive parsing,
    // never titles, continuation tokens, response documents or HTTP requests.
    private sealed class Feed
    {
        internal readonly Profile Profile;
        internal readonly Dictionary<string, HistoryPoint> Positions = new();
        internal readonly Dictionary<string, Task> Details = new();
        internal readonly HashSet<string> CancelledDetails = new();
        internal readonly HashSet<string> Protected = new();
        internal readonly Dictionary<string, (string Token, DateTimeOffset Until)> RemovalActions = new();
        internal readonly Dictionary<string, ManualJob> ManualJobs = new();
        internal readonly Dictionary<string, SharedItem> Shared = new();
        internal Task<string>? Running;
        internal DateTimeOffset Last, RetryAfter, ActiveUntil;
        internal bool Full, WasActive;
        internal PersonalYouTubeStore.HistoryImport? Completed;
        internal Walk? Import;
        internal string State;
        internal int Failures;
        internal int UploadIndex;
        internal DateTimeOffset NextUploads;
        internal DateTimeOffset ContinueAt;
        internal Feed(Profile profile, PersonalYouTubeStore.HistoryImport? completed)
        {
            Profile = profile;
            Completed = completed;
            State = completed == null ? "Waiting" : "Synced";
        }
    }

    private readonly ConcurrentDictionary<Guid, Feed> _feeds = new();
    private readonly SemaphoreSlim _backgroundSlots = new(3);
    internal Func<Guid, Remote.Tree?> TreeFor { get; set; } = _ => null;
    private bool Current(Feed f) => _feeds.TryGetValue(f.Profile.OwnerUserId, out var live)
        && ReferenceEquals(f, live) && Valid(f.Profile);

    internal void Track(Profile profile)
    {
        if (!CanTrack || profile.HistoryLink == Guid.Empty || !Valid(profile)) return;
        if (_feeds.TryGetValue(profile.OwnerUserId, out var current) && current.Profile.Revision == profile.Revision) return;
        var feed = new Feed(profile, _store.LastImport(profile));
        _feeds.AddOrUpdate(profile.OwnerUserId, feed, (_, old) =>
            old.Profile.Revision >= profile.Revision ? old : feed);
    }

    private Remote.Tree? MatchingTree(Profile profile)
    {
        var tree = TreeFor(profile.OwnerUserId);
        return tree?.Identity.Revision == profile.Revision && tree.Identity.OwnerUserId == profile.OwnerUserId
            && tree.Identity.GenerationId == profile.GenerationId && tree.Identity.HistoryLink == profile.HistoryLink
            && profile.Channels.All(tree.Listings.ContainsKey) ? tree : null;
    }

    internal HistorySyncView? Progress(Guid owner, long revision)
    {
        if (!_feeds.TryGetValue(owner, out var f) || f.Profile.Revision != revision || !Current(f)) return null;
        var tree = MatchingTree(f.Profile);
        int total = 0, played = 0, partial = 0;
        if (tree != null)
        {
            var watch = _store.ReadWatch(f.Profile);
            foreach (var node in tree.Items.Values)
            {
                if (node.Video == null) continue;
                total++;
                if (watch.Marks?.GetValueOrDefault(node.ChannelId)?.Contains(node.Id) == true) played++;
                else if (watch.Progress?.GetValueOrDefault(node.Id)?.Position > 0) partial++;
            }
        }
        lock (f)
            return new(f.State, f.Last == default ? f.Completed?.Finished : f.Last,
                f.Import?.Pages ?? f.Completed?.Pages ?? 0, f.Import?.Entries ?? f.Completed?.Entries ?? 0,
                f.Import?.Matched.Count ?? f.Completed?.Matched ?? 0, total, played, partial);
    }

    internal bool Tracked(Guid owner) => _feeds.ContainsKey(owner);

    internal Task<string> Channel(Guid owner) => Schedule(owner, TimeSpan.FromMinutes(1), true);
    internal Task<string> FullSync(Guid owner) => Schedule(owner, TimeSpan.Zero, true, true);

    internal Task<string> Tick(Guid owner, bool active)
    {
        if (!_feeds.TryGetValue(owner, out var f)) return Task.FromResult("Unavailable");
        lock (f)
        {
            active |= f.ActiveUntil > _now();
            var opening = active && !f.WasActive;
            f.WasActive = active;
            return Schedule(owner, TimeSpan.FromMinutes(opening ? 1 : active ? 5 : 30), false);
        }
    }

    private Task<string> Schedule(Guid owner, TimeSpan minimum, bool activity, bool full = false)
    {
        if (!_feeds.TryGetValue(owner, out var f) || _shutdown.IsCancellationRequested)
            return Task.FromResult("Unavailable");
        lock (f)
        {
            var now = _now();
            if (activity) f.ActiveUntil = now.AddMinutes(5);
            if (f.Running is { IsCompleted: false })
            {
                f.Full |= full;
                return f.Running;
            }
            var needsImport = f.Completed == null || f.Import != null;
            if (!full && (now < f.RetryAfter || (needsImport ? now < f.ContinueAt : now - f.Last < minimum)))
                return Task.FromResult("Cached");
            f.Full = full || needsImport;
            if (f.Full && f.Profile.Channels.Length != 0 && MatchingTree(f.Profile) == null)
            {
                f.State = "Waiting";
                return Task.FromResult("Waiting");
            }
            f.State = f.Full ? "Importing" : "Refreshing";
            if (f.Full) f.Import ??= new Walk();
            if (f.Import?.Next == null) f.Protected.Clear();
            f.Protected.UnionWith(f.Details.Keys);
            return f.Running = Task.Run(() => ReadFeed(f));
        }
    }

    private static string? NextPage(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Object)
        {
            var value = Text(Field(data, "nextContinuationData"), "continuation")
                ?? Text(Field(data, "continuationItemRenderer", "continuationEndpoint", "continuationCommand"), "token");
            if (value is { Length: > 8192 }) throw new InvalidDataException();
            if (!string.IsNullOrEmpty(value)) return value;
            foreach (var pair in data.EnumerateObject())
                if (NextPage(pair.Value) is { } hit) return hit;
        }
        if (data.ValueKind == JsonValueKind.Array)
            foreach (var entry in data.EnumerateArray())
                if (NextPage(entry) is { } hit) return hit;
        return null;
    }

    private async Task<string> ReadFeed(Feed f)
    {
        var trace = new ReportTrace();
        var result = "Failed";
        var pages = 0;
        var mode = "Recent";
        int rows = 0, points = 0, hits = 0, missing = 0, removable = 0;
        try
        {
            await _backgroundSlots.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(35));
                var ct = timeout.Token;
                var seen = new HashSet<string>();
                var tree = MatchingTree(f.Profile);
                var targets = tree?.Items.Values.Where(n => n.Video != null)
                    .Select(n => n.Video!.ProviderIds["YouTube"]).ToHashSet(StringComparer.Ordinal);
                var walk = f.Import ?? new Walk();
                while (Current(f))
                {
                    var observed = DateTimeOffset.UtcNow;
                    var response = await BrowseHistory(f.Profile, () => Current(f), ct, trace, walk.Next).ConfigureAwait(false);
                    var contents = BrowseContents(response, walk.Next);
                    if (contents.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                        throw trace.Reject("NoContents");
                    var page = new Dictionary<string, HistoryPoint>();
                    var entries = 0;
                    foreach (var row in Rows(contents))
                    {
                        entries++;
                        var match = targets?.Contains(row.Video) == true;
                        if (match && ObserveRemoval(f, row.Video, row.Data)) removable++;
                        if (Row(row.Data, row.Video, TimeSpan.MaxValue.TotalSeconds) is not { } point)
                        {
                            if (match) missing++;
                            continue;
                        }
                        points++;
                        if (match) hits++;
                        if (!walk.Matched.Contains(row.Video) && seen.Add(row.Video)) page.Add(row.Video, point);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (!Current(f)) break;
                    await Apply(f, page, observed, false).ConfigureAwait(false);
                    rows += entries;
                    pages++;
                    if (pages == 1 && Tv && tree != null && f.NextUploads <= _now())
                        await FillFromUploads(f, tree, ct).ConfigureAwait(false);
                    lock (f)
                    {
                        f.Last = _now();
                        if (!f.Full) { result = "Synced"; break; }
                        mode = f.Completed == null ? "Initial" : "Manual";
                        f.Import = walk;
                        f.State = "Importing";
                        walk.Pages++;
                        walk.Entries += entries;
                        if (targets != null)
                            foreach (var id in page.Keys)
                                if (targets.Contains(id)) walk.Matched.Add(id);
                    }

                    var next = NextPage(contents);
                    if (next == null)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!Current(f) || (f.Profile.Channels.Length > 0 && MatchingTree(f.Profile) != tree)) break;
                        var summary = new PersonalYouTubeStore.HistoryImport(_now(), walk.Pages, walk.Entries, walk.Matched.Count);
                        if (!_store.CompleteImport(f.Profile, summary)) break;
                        lock (f)
                        {
                            f.Completed = summary;
                            f.Import = null;
                        }
                        result = "Synced";
                        break;
                    }
                    if (next == walk.Next || !walk.Tokens.Add(next)) throw trace.Reject("RepeatedPage");
                    walk.Next = next;
                    // Finish the page before pausing, then resume at its successor.
                    if (pages >= 20 || seen.Count >= 2000 || timeout.IsCancellationRequested)
                    {
                        result = "Partial";
                        lock (f) f.ContinueAt = _now().AddMinutes(1);
                        break;
                    }
                }
            }
            finally { _backgroundSlots.Release(); }
        }
        catch (Exception ex)
        {
            if (!_shutdown.IsCancellationRequested) LogLookup(trace, null, ex);
            lock (f)
            {
                // A failed pass never creates the completion marker. Expired
                // continuations can be recovered by restarting at the newest page.
                if (f.Import != null && (ex is InvalidDataException || f.Failures >= 2))
                    f.Import = new Walk();
                f.RetryAfter = _now().AddMinutes(1 << Math.Min(5, f.Failures++));
            }
        }
        finally
        {
            lock (f)
            {
                if (result == "Synced") { f.Failures = 0; f.RetryAfter = default; }
                if (f.Full && result != "Partial")
                    foreach (var job in f.ManualJobs.Values) job.Removal.TrySetResult(null);
                f.State = result;
                f.Running = null;
            }
        }
        if (pages > 0)
        {
            LogLookup(trace, mode + result);
            if (mode != "Recent" || hits > 0)
                LogCounts($"Feed pages={pages} rows={rows} positions={points} hits={hits} missing={missing} removable={removable}");
        }
        return result;
    }

    // A detail read runs independently of the background queue. Its result
    // is valid only while this exact profile and video request are current.
    internal Task Detail(Guid owner, string video, long duration)
    {
        if (duration <= 0 || !VideoId(video) || !_feeds.TryGetValue(owner, out var f)) return Task.CompletedTask;
        lock (f)
        {
            f.ActiveUntil = _now().AddMinutes(5);
            if (f.Details.TryGetValue(video, out var existing)) return existing;
            if (f.Details.Count >= 12) return Task.CompletedTask;
            if (f.Running != null || f.Import != null) f.Protected.Add(video);
            return f.Details[video] = Task.Run(async () =>
            {
                var observed = DateTimeOffset.UtcNow;
                try
                {
                    var resume = await LookupAsync(f.Profile, video, duration, () => Current(f), _shutdown.Token).ConfigureAwait(false);
                    if (resume is not { } hit || !Current(f)) return;
                    var point = new HistoryPoint(hit.Estimated ? hit.Seconds * 100 / TimeSpan.FromTicks(duration).TotalSeconds
                        : hit.Seconds, hit.Estimated);
                    await Apply(f, new() { [video] = point }, observed, true).ConfigureAwait(false);
                }
                catch (Exception) { /* Navigation and playback must survive provider outages. */ }
                finally
                {
                    lock (f)
                    {
                        f.Details.Remove(video);
                        f.CancelledDetails.Remove(video);
                    }
                }
            });
        }
    }

    internal void Protect(Guid owner, string video, bool cancelManual = true)
    {
        if (!_feeds.TryGetValue(owner, out var f)) return;
        lock (f)
        {
            f.Positions.Remove(video);
            if (cancelManual && f.ManualJobs.TryGetValue(video, out var job)) job.Cancel();
            if (f.Details.ContainsKey(video)) f.CancelledDetails.Add(video);
            if (f.Running != null || f.Import != null) f.Protected.Add(video);
        }
    }

    private async Task Apply(Feed f, Dictionary<string, HistoryPoint> page, DateTimeOffset observed,
        bool detail, bool restore = false)
    {
        var profile = f.Profile;
        var owner = profile.OwnerUserId;
        var changes = new List<PersonalYouTubeStore.Checkpoint>();
        var shared = new List<SharedItem>();
        if (!Current(f)) return;
        var eligible = new Dictionary<string, HistoryPoint>();
        lock (_sync)
        lock (f)
        {
            foreach (var (video, point) in page)
            {
                if ((detail ? f.CancelledDetails : f.Protected).Contains(video) || Active(owner, video)
                    || f.ManualJobs.ContainsKey(video)) continue;
                if (restore && (!f.Positions.TryGetValue(video, out var latest) || latest != point)) continue;
                eligible[video] = point;
                if (f.Positions.TryGetValue(video, out var previous) &&
                    (previous == point || !previous.Estimated && point.Estimated)) continue;
                if (!f.Positions.ContainsKey(video) && f.Positions.Count >= 2000)
                    f.Positions.Remove(f.Positions.Keys.First());
                f.Positions[video] = point;
                if (f.Shared.TryGetValue(video, out var item)) shared.Add(item);
            }
        }
        var tree = TreeFor(owner);
        if (tree?.Identity.Revision == profile.Revision && tree.Identity.HistoryLink == profile.HistoryLink
            && tree.Identity.OwnerUserId == owner && eligible.Count != 0)
        {
            foreach (var node in tree.Items.Values)
            {
                if (node.Video?.RunTimeTicks is not > 0 || !node.Video.ProviderIds.TryGetValue("YouTube", out var video)
                    || !eligible.TryGetValue(video, out var point) || Active(owner, video)) continue;
                var length = node.Video.RunTimeTicks.Value;
                if (point.Resolve(TimeSpan.FromTicks(length).TotalSeconds) is not { } position) continue;
                var ticks = TimeSpan.FromSeconds(position.Seconds).Ticks;
                changes.Add(new(node.ChannelId, node.Id, ticks, ticks >= length * .95, point.Estimated));
            }
        }
        if (!Current(f)) return;
        var changed = _store.SaveBatch(profile, changes, observed, restore: restore);
        if (Current(f)) await NotifyChanges(profile, changed, shared).ConfigureAwait(false);
    }
}
