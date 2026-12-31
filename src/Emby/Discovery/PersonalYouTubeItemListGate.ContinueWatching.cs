using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    // Keep Emby's Next Up selection for real series. Our uploads are episodes
    // without a SeriesPresentationUniqueKey, so ask for their positions alone
    // after the native Home transaction has released its database connection.
    private sealed class ContinueWatchingPage
    {
        private readonly string _sectionId;
        private readonly User _user;
        private readonly IReadOnlyDictionary<long, BaseItem> _inventory;
        private bool _resumeSection;
        private Channel? _root;
        private DtoOptions? _options;
        private Remote? _remote;
        private Remote.Tree? _tree;
        private int _start, _limit;

        internal ContinueWatchingPage(string sectionId, User user, IReadOnlyDictionary<long, BaseItem> inventory)
        {
            _sectionId = sectionId;
            _user = user;
            _inventory = inventory;
        }

        internal bool Bound => _root != null;

        internal void BindSection(List<Tuple<ContentSection, BaseItem>> sections) =>
            _resumeSection = sections.FirstOrDefault(t => string.Equals(t.Item1.Id, _sectionId,
                StringComparison.OrdinalIgnoreCase))?.Item1.SectionType == "resume";

        internal void BindQuery(InternalItemsQuery query, Scope scope)
        {
            // Only Emby's resolved, permission-filtered ancestors count. A
            // section id by itself cannot grant access to the YouTube channel.
            if (Bound || !_resumeSection || _channels == null || scope.ViewSourceAllowed == null) return;
            var root = ResumeRoot(query, _channels, scope.ViewSourceAllowed);
            if (root == null) return;

            _root = root;
            _options = query.DtoOptions;
            _start = Math.Max(0, query.StartIndex ?? 0);
            _limit = Math.Max(0, query.Limit ?? int.MaxValue);
            // Without Next Up, native results can contain many uploads from
            // one channel. Keep those from crowding out movies before paging.
            // An empty ancestor filter would include every library.
            if (!query.IsNextUpQuery)
            {
                var others = query.Ancestors.Where(a => a.InternalId != root.InternalId).ToArray();
                if (others.Length > 0) query.Ancestors = others;
            }
            query.StartIndex = 0;
            if (query.Limit.HasValue) query.Limit = (int)Math.Min(_inventory.Count, (long)_start + _limit);
        }

        internal bool Allowed() => !Bound || (Plugin.Instance?.Options.ShowYouTubeInContinueWatching == true
            && _root!.IsVisible(_user) && (_tree == null || _remote!.Allowed(_tree, _user, _root)));

        private IEnumerable<ResumeCard> Shared(Scope scope, string client)
        {
            var service = Plugin.ResolveService<IDtoService>()
                ?? throw new InvalidOperationException("Emby DTO service unavailable.");
            var items = _library!.GetItemList(new InternalItemsQuery(_user)
            {
                Ancestors = new BaseItem[] { _root! }, Recursive = true,
                IncludeItemTypes = new[] { "Episode", "Video" },
                IsResumable = true, IsHiddenFromResume = false,
                EnforceContentRestriction = true, EnforceShareLevel = true,
                GroupByPresentationUniqueKey = false, EnableTotalRecordCount = false,
                ExcludeItemIds = scope.Forbidden, DtoOptions = _options!,
                OrderBy = new[] { ("DatePlayed", SortOrder.Descending) }
            }, scope.Request.CancellationToken);
            var videos = items.OfType<Video>().Where(item => IsUpload(item.InternalId)
                && RegularUpload(item, _inventory) && item.IsVisible(_user))
                .DistinctBy(item => item.InternalId).ToDictionary(item => item.InternalId);
            if (videos.Count == 0) yield break;
            var dtos = service.GetBaseItemDtos(videos.Values.ToArray(), _options!, _user);
            // Apply the same nested-reference checks and DTO copy as the native row.
            var visible = scope.FilterSection!(new() { Items = dtos });
            foreach (var dto in visible.Items)
            {
                if (!long.TryParse(dto.Id, out var id) || !videos.TryGetValue(id, out var item)
                    || dto.UserData is not { } data
                    || !ResumePosition(data.PlaybackPositionTicks, item.RunTimeTicks)) continue;
                var video = item.GetProviderId("YouTube");
                dto.RunTimeTicks = item.RunTimeTicks;
                dto.SupportsResume = true;
                SetResume(data, data.PlaybackPositionTicks, item.RunTimeTicks.GetValueOrDefault());
                if (PersonalYouTubeTv.SupportsClient(client) || YouTubeChannel.IsAndroidTvClient(client))
                    PlaybackIntentInterceptor.NormalizeSharedItem(dto, client);
                yield return new(video, SharedResumeChannel(item, _inventory), data.LastPlayedDate, () => dto);
            }
        }

        private bool IsUpload(long id)
        {
            if (!_inventory.TryGetValue(id, out var item) || item is not Video) return false;
            // Check the actual provider ancestry, including playlists and
            // media subfolders. Other libraries can carry YouTube IDs too.
            var visited = new HashSet<long>();
            while (visited.Add(item.InternalId))
            {
                if (item.ParentId == _root!.InternalId) return true;
                if (!_inventory.TryGetValue(item.ParentId, out item) || item is not Folder) break;
            }
            return false;
        }

        private IEnumerable<ResumeCard> Personal(Scope scope, string client)
        {
            var remote = PersonalYouTubeJobs.Current?.Remote;
            var tree = remote?.For(_user.Id);
            if (remote == null || tree == null || tree.Identity.HistoryLink == Guid.Empty
                || !remote.Allowed(tree, _user, _root!)) yield break;
            var watch = new WatchState(tree, remote.ReadWatch(tree));
            if (watch.Data.Progress == null) yield break;
            var tags = new Lazy<Func<string, string>?>(() => AuthorizeImages(remote, tree, scope.Request,
                _user, scope.ServiceToken, client));
            foreach (var (node, progress) in PersonalResume(_user.Id, tree, watch.Data))
            {
                var video = node.Video!;
                yield return new(video.Id, node.ChannelId, progress.Updated, () =>
                {
                    _remote = remote;
                    _tree = tree;
                    var card = ToItem(node, _root!, watch, YouTubeChannel.IsAndroidTvClient(client),
                        PersonalYouTubeTv.SupportsClient(client) ? remote.Tv : null, tags.Value);
                    card.SeriesName = video.SeriesName;
                    card.UserData.LastPlayedDate = progress.Updated;
                    return card;
                });
            }
        }

        internal QueryResult<BaseItemDto> Merge(QueryResult<BaseItemDto> visible, Scope scope)
        {
            var auth = _authorization!.GetAuthorizationInfo(scope.Request);
            if (auth.User?.Id != _user.Id || auth.Token != scope.ServiceToken || !Allowed())
                throw new ResourceNotFoundException("Items not found.");
            var client = auth.Client ?? "";
            BaseItemDto[] page;
            try
            {
                var native = visible.Items.Where(dto => !long.TryParse(dto.Id, out var id) || !IsUpload(id));
                var cards = Shared(scope, client).Concat(Personal(scope, client));
                page = ResumeItems(native, cards, _start, _limit);
            }
            catch (Exception error) when (error is not OperationCanceledException && error is not ResourceNotFoundException)
            {
                // Optional enrichment must never take the user's Home row down.
                Diagnose(scope.Dto, "continue-watching", AuthKind(scope), error, 0);
                page = visible.Items.Skip(_start).Take(_limit).ToArray();
            }
            scope.Request.Response.AddHeader("Cache-Control", "private, no-store");
            return new() { Items = page, TotalRecordCount = page.Length };
        }
    }

    internal static bool RegularUpload(Video item, IReadOnlyDictionary<long, BaseItem> inventory) =>
        YouTubeImageProvider.TryGetVideoId(item) is { } video && item.ExternalId == video
        && inventory.TryGetValue(item.ParentId, out var parent)
        && parent.ExternalId?.StartsWith("channelshorts_x_", StringComparison.Ordinal) != true;

    internal static string? SharedResumeChannel(Video item, IReadOnlyDictionary<long, BaseItem> inventory)
    {
        // Playlists and searches can contain many uploaders. Never use the
        // playlist id, display name or Emby's common provider as a channel id.
        if (YouTubeChannel.SharedDetails(item.ExternalId)?.Channel is { Length: > 0 } channel)
            return channel;
        return inventory.TryGetValue(item.ParentId, out var folder)
            && YouTubeFolderWatchStateSynchronizer.IsManagedFolder(folder)
            ? folder.ExternalId.Split("_x_", 2)[1] : null;
    }

    internal static IEnumerable<(Remote.Node Node, PersonalYouTubeStore.VideoProgress Progress)> PersonalResume(
        Guid owner, Remote.Tree tree, PersonalYouTubeStore.WatchData data)
    {
        if (tree.Identity.OwnerUserId != owner || tree.Identity.HistoryLink == Guid.Empty
            || data.Progress == null) yield break;
        foreach (var (id, progress) in data.Progress)
        {
            if (!tree.Items.TryGetValue(id, out var node) || node.ChannelId != progress.Channel
                || node.Video is not { } video || video.Id != video.ProviderIds["YouTube"]
                || !ResumePosition(progress.Position, video.RunTimeTicks)) continue;
            yield return (node, progress);
        }
    }

    internal static Channel? ResumeRoot(InternalItemsQuery query, IChannelManager channels,
        Func<Folder, bool> allowed) => query.IsResumable == true
        && query.IsHiddenFromResume == false && query.Ancestors is { Length: > 0 }
        && query.Parent == null && string.IsNullOrEmpty(query.SearchTerm)
        && query.DtoOptions.EnableUserData
        && query.IncludeItemTypes.Contains("Episode", StringComparer.OrdinalIgnoreCase)
        && !query.ExcludeItemTypes.Contains("Episode", StringComparer.OrdinalIgnoreCase)
        ? query.Ancestors.OfType<Channel>().FirstOrDefault(channel => allowed(channel)
            && YouTubeFolderWatchStateSynchronizer.OwnsChannel(channels, channel))
        : null;

    // Home visibility is independent of the playback checkpoint threshold.
    internal static bool ResumePosition(long position, long? duration) =>
        duration is > 0 && (position >= 2 * TimeSpan.TicksPerMinute || position >= duration.Value * .05m)
        && duration.Value - position >= ResumeSeekPolicy.ResumeSeekEndGuardTicks
        && position < duration.Value * .95;

    internal sealed record ResumeCard(string Video, string? ChannelId, DateTimeOffset? Updated, Func<BaseItemDto> Project);

    internal static BaseItemDto[] ResumeItems(IEnumerable<BaseItemDto> native, IEnumerable<ResumeCard> videos,
        int start, int limit)
    {
        // Next Up cards often have no date of their own. Use the next known
        // date as a floor so they cannot push an older upload above a newer
        // movie. Preserve the relative order of Emby's results.
        var originals = native.ToArray();
        var dates = new DateTimeOffset[originals.Length + 1];
        for (var i = originals.Length - 1; i >= 0; i--)
            dates[i] = originals[i].UserData?.LastPlayedDate ?? dates[i + 1];
        // Shared and personal uploads compete for the same slot. A duplicate
        // from a playlist may lack an uploader id until metadata is refreshed.
        var newest = videos.OrderByDescending(v => v.Updated).ToArray();
        var uploaders = newest.Where(v => !string.IsNullOrEmpty(v.ChannelId))
            .DistinctBy(v => v.Video).ToDictionary(v => v.Video, v => v.ChannelId);
        var additions = new Queue<ResumeCard>(newest.DistinctBy(v => v.Video)
            .DistinctBy(v => uploaders.GetValueOrDefault(v.Video) ?? "video:" + v.Video));
        IEnumerable<Func<BaseItemDto>> Merge()
        {
            for (var i = 0; i < originals.Length; i++)
            {
                while (additions.TryPeek(out var video) && video.Updated > dates[i])
                    yield return additions.Dequeue().Project;
                var item = originals[i];
                yield return () => item;
            }
            while (additions.TryDequeue(out var remaining)) yield return remaining.Project;
        }
        return Merge().Skip(start).Take(limit).Select(project => project()).ToArray();
    }
}
