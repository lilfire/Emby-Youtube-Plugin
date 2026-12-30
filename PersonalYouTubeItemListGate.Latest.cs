using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Api;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    // Request-local only. Emby stores the shared provider as the section's
    // parent. Virtual items never enter its index, saved layout or DTO cache.
    private sealed class PersonalLatestPage
    {
        private readonly BaseItemsRequest _query;
        private readonly Remote _remote;
        private readonly Remote.Tree _tree;
        private readonly User _user;
        private readonly IReadOnlyDictionary<long, BaseItem> _inventory;
        private readonly int _start, _limit;
        private Channel? _root;
        private bool? _played;

        internal PersonalLatestPage(BaseItemsRequest query, Remote remote, Remote.Tree tree, User user,
            IReadOnlyDictionary<long, BaseItem> inventory)
        {
            _query = query;
            _remote = remote;
            _tree = tree;
            _user = user;
            _inventory = inventory;
            _start = Math.Max(0, query.StartIndex ?? 0);
            _limit = Math.Max(0, query.Limit ?? 10); // UserViewManager.GetLatestItems default
        }

        internal void Bind(List<Tuple<ContentSection, BaseItem>> sections)
        {
            // Match the same first section Emby selects, after access filtering.
            // A request naming the section alone does not authorize a merge.
            var row = sections.FirstOrDefault(t => string.Equals(t.Item1.Id,
                YouTubeHomeSectionManager.CombinedId, StringComparison.OrdinalIgnoreCase));
            if (row?.Item2 is not Channel root || row.Item1.SectionType != "latestmedia"
                || _channels == null || !YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, root)
                || row.Item1.GetType().GetProperty("ParentId")?.GetValue(row.Item1) as string != root.GetClientId())
                return;
            _root = root;
            var filter = row.Item1.GetType().GetProperty("Query")?.GetValue(row.Item1);
            _played = filter?.GetType().GetProperty("IsPlayed")?.GetValue(filter) as bool?;
            // Ask Emby for the shared prefix. Offset applies to the merged list.
            _query.StartIndex = 0;
            _query.Limit = (int)Math.Min(_inventory.Count, (long)_start + _limit);
        }

        internal bool Allowed() => _root == null || (Plugin.Instance?.Options.ShowLatestYouTubeOnHome == true
            && _remote.Allowed(_tree, _user, _root));

        internal QueryResult<BaseItemDto> Merge(QueryResult<BaseItemDto> visible, IRequest request)
        {
            if (_root == null) return visible;
            if (!Allowed()) throw new ResourceNotFoundException("Items not found.");
            var info = _authorization!.GetAuthorizationInfo(request);
            _remote.Root = _root; // Home can be the first request after startup.
            request.Response.AddHeader("Cache-Control", "private, no-store");
            var tag = AuthorizeImages(_remote, _tree, request, _user, info.Token, info.Client);
            var watch = new WatchState(_tree, _remote.ReadPlayed(_tree));
            var androidTv = YouTubeChannel.IsAndroidTvClient(info.Client);
            var tv = PersonalYouTubeTv.SupportsClient(info.Client) ? _remote.Tv : null;
            var personal = _tree.Items.Values.Where(n => n.Video != null
                && (!_played.HasValue || watch.VideoPlayed(n) == _played.Value));
            var items = LatestItems(visible.Items, _inventory, personal, _start, _limit,
                node => ToItem(node, _root, watch, androidTv, tv, tag));
            return new() { Items = items, TotalRecordCount = items.Length };
        }
    }

    // Shared DTOs can omit dates and ProviderIds depending on the client's
    // Fields. Read those from the authorized native item without changing the DTO.
    internal static BaseItemDto[] LatestItems(IEnumerable<BaseItemDto> shared,
        IReadOnlyDictionary<long, BaseItem> inventory, IEnumerable<Remote.Node> personal,
        int start, int limit, Func<Remote.Node, BaseItemDto> project)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(DateTimeOffset? Published, BaseItemDto? Shared, Remote.Node? Personal)>();
        foreach (var item in shared)
        {
            if (item.IsFolder == true || !long.TryParse(item.Id, out var id)
                || !inventory.TryGetValue(id, out var stored) || stored is not Video) continue;
            var video = stored.GetProviderId("YouTube");
            if (!string.IsNullOrEmpty(video) && !seen.Add(video)) continue;
            candidates.Add((stored.PremiereDate ?? stored.DateCreated, item, null));
        }
        foreach (var node in personal)
        {
            if (node.Video is not { } video || !seen.Add(video.ProviderIds["YouTube"])) continue;
            candidates.Add((video.PremiereDate ?? video.DateCreated, null, node));
        }
        return candidates.OrderByDescending(c => c.Published).Skip(start).Take(limit)
            .Select(c => c.Shared ?? project(c.Personal!)).ToArray();
    }
}
