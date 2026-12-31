using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;
using Profile = Emby.YouTubePlugin.PersonalYouTubeStore.Prepared;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    private sealed record SharedItem(string Id, string Video, long Duration, UserItemDataDto Original);
    private ISessionManager? _manager;
    private IUserManager? _users;
    private Remote? _remote;
    internal Func<Guid, UserItemDataDto[], Task>? Publish { get; set; }

    internal void StartSync(Remote remote, IUserManager users, string directory)
    {
        if (!CanTrack || _remote != null) return;
        TreeFor = remote.For;
        _remote = remote;
        _users = users;
        _manager = Plugin.ResolveService<ISessionManager>();
        Publish = SendChanges;
        if (_manager != null) _manager.SessionStarted += Opened;
        _ = Task.Run(async () =>
        {
            try
            {
                if (Directory.Exists(directory))
                    foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var owner))
                            Register(owner);
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
                do
                {
                    try
                    {
                        var active = new HashSet<Guid>();
                        if (_manager != null)
                            foreach (var session in _manager.Sessions)
                                if (session.IsActive && session.LastActivityDate > _now().AddMinutes(-5)
                                    && Guid.TryParse(session.UserId, out var id)) active.Add(id);
                        foreach (var owner in _feeds.Keys)
                            if (_enabled(owner)) _ = Tick(owner, active.Contains(owner));
                    }
                    catch (Exception) { PluginLog.Write("[YT] History scheduler skipped a cycle."); }
                } while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) { }
            catch (Exception) { PluginLog.Write("[YT] History scheduler unavailable."); }
        });
    }

    private void Opened(object? sender, SessionEventArgs e)
    {
        if (!_shutdown.IsCancellationRequested && Guid.TryParse(e.SessionInfo?.UserId, out var owner))
            _ = Channel(owner);
    }

    internal void Register(Guid owner, bool initial = false)
    {
        try
        {
            if (!CanTrack || _shutdown.IsCancellationRequested) return;
            var view = _store.Read(owner);
            if (view.HistoryLink == Guid.Empty || view.State != "Draft") { _feeds.TryRemove(owner, out _); return; }
            var profile = _store.Prepare(owner);
            Track(profile);
            if (initial) _ = FullSync(owner);
            else _ = Tick(owner, false);
        }
        catch (Exception) { PluginLog.Write("[YT] History registration skipped."); }
    }

    // Restored channel listings may be ready after the first background read.
    internal void TreeReady(Profile profile)
    {
        if (!CanTrack || profile.HistoryLink == Guid.Empty) return;
        try { Track(profile); }
        catch (Exception) { return; }
        if (!_feeds.TryGetValue(profile.OwnerUserId, out var f)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                Task<string>? loading;
                lock (f) loading = f.Running;
                if (loading != null) await loading.ConfigureAwait(false);
                Dictionary<string, HistoryPoint> cached;
                DateTimeOffset observed;
                lock (f) { cached = new(f.Positions); observed = f.Last; }
                if (cached.Count != 0 && observed != default) await Apply(f, cached, observed, false, restore: true).ConfigureAwait(false);
                _ = Tick(profile.OwnerUserId, false);
            }
            catch (Exception) { PluginLog.Write("[YT] History cache unavailable."); }
        });
    }

    internal void SharedView(Guid owner, string video, BaseItemDto dto, long duration, bool detail)
    {
        if (duration <= 0 || dto.UserData == null || !VideoId(video) || !_feeds.TryGetValue(owner, out var f)) return;
        var item = new SharedItem(dto.Id, video, duration, PlaybackIntentInterceptor.CloneData(dto.UserData));
        lock (f)
        {
            if (f.Shared.Count >= 2000 && !f.Shared.ContainsKey(video)) f.Shared.Remove(f.Shared.Keys.First());
            f.Shared[video] = item;
            if (Updated(f, item) is { } updated) dto.UserData = updated;
        }
        if (detail) _ = Detail(owner, video, duration);
        else _ = Channel(owner);
    }

    private static UserItemDataDto? Updated(Feed f, SharedItem item)
    {
        if (!f.Positions.TryGetValue(item.Video, out var point)
            || point.Resolve(TimeSpan.FromTicks(item.Duration).TotalSeconds) is not { } value) return null;
        var ticks = TimeSpan.FromSeconds(value.Seconds).Ticks;
        if (ticks <= item.Original.PlaybackPositionTicks) return null;
        var data = PlaybackIntentInterceptor.CloneData(item.Original);
        data.ItemId = item.Id;
        if (ticks >= item.Duration * .95)
        {
            data.Played = true;
            data.PlayCount = Math.Max(1, data.PlayCount.GetValueOrDefault());
            ticks = 0;
        }
        PersonalYouTubeItemListGate.SetResume(data, ticks, item.Duration);
        return data;
    }

    internal void LocalChange(Profile profile, IEnumerable<string> nodes)
    {
        if (Publish == null || profile.HistoryLink == Guid.Empty) return;
        var ids = nodes.ToArray();
        _ = Task.Run(() => NotifyChanges(profile, ids, Array.Empty<SharedItem>()));
    }

    private async Task NotifyChanges(Profile profile, IReadOnlyCollection<string> changed, IEnumerable<SharedItem> shared)
    {
        try
        {
            var owner = profile.OwnerUserId;
            if (Publish == null || !_feeds.TryGetValue(owner, out var f) || !Current(f)
                || f.Profile.Revision != profile.Revision) return;
            var rows = new List<UserItemDataDto>();
            if (changed.Count != 0 && TreeFor(owner) is { } tree && tree.Identity.Revision == profile.Revision)
                rows.AddRange(PersonalYouTubeItemListGate.ChangedRows(tree, _store.ReadWatch(profile), changed));
            lock (f)
                foreach (var item in shared)
                    if (Updated(f, item) is { } data) rows.Add(data);
            foreach (var batch in rows.Chunk(100))
                if (Current(f)) await Publish(owner, batch).ConfigureAwait(false);
        }
        catch (Exception) { PluginLog.Write("[YT] History notification unavailable."); }
    }

    private async Task SendChanges(Guid owner, UserItemDataDto[] rows)
    {
        if (_manager == null || _remote == null || _users?.GetUserById(owner.ToString("N")) is not { } user
            || !_feeds.TryGetValue(owner, out var f) || !Current(f)) return;
        var tree = TreeFor(owner);
        var personal = tree != null && _remote.Root is { } root && _remote.Allowed(tree, user, root);
        var allowed = new List<UserItemDataDto>();
        foreach (var row in rows)
        {
            if (personal && tree!.Items.ContainsKey(row.ItemId)) allowed.Add(row);
            else
            {
                SharedItem? match;
                lock (f) match = f.Shared.Values.FirstOrDefault(i => i.Id == row.ItemId);
                if (match != null && _remote.SharedAllowed(match.Id, match.Video, user)) allowed.Add(row);
            }
        }
        if (allowed.Count == 0 || !Current(f)) return;
        var data = new UserDataChangeInfo { UserId = owner.ToString("N"), UserDataList = allowed.ToArray() };
        await _manager.SendMessageToUserSessions(new[] { user.InternalId }, "UserDataChanged", data, _shutdown.Token)
            .ConfigureAwait(false);
    }
}
