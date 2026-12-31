using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Api;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;
using System.Globalization;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeItemListGate
{
    private static IChannelManager? _channels;
    private static string? _serverId;
    private static readonly HttpClient Images = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    internal static void InitializeChannels(IChannelManager channels, string serverId)
    { _channels = channels; _serverId = serverId; }

    internal static (Video Item, Channel Root)? SharedVideo(string id, string video)
    {
        if (_channels == null || !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var key)
            || _library?.GetItemById(key) is not Video item || YouTubeImageProvider.TryGetVideoId(item) != video
            || item.ExternalId.StartsWith("LIVE_", StringComparison.Ordinal)
            || !PersonalYouTubeTv.Supports(item.RunTimeTicks, video)
            || item.FindParent<Channel>() is not { } root || !YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, root))
            return null;
        return (item, root);
    }

    private sealed record PersonalRootPage(object Request, Func<bool> Allowed, (BaseItemDto Item, string ChannelId)[] Folders, IReadOnlyDictionary<long, BaseItem> Inventory,
        int Start, int? Limit, string Sort, bool Descending);

    private static Func<string, string>? AuthorizeImages(Remote remote, Remote.Tree tree, IRequest request,
        User user, string? token, string? client)
    {
        if (string.IsNullOrEmpty(token) || !UserTokenActive(token, user.InternalId)) return null;
        if (YouTubeChannel.IsAndroidTvClient(client) && request.RemoteIp?.ToString() is { Length: > 0 } address)
        {
            request.Response.AddHeader("Cache-Control", "private, no-store");
            return remote.TvImageTags(user, token, tree, address);
        }
        var secure = request.IsSecureConnection || request.Headers["X-Forwarded-Proto"] == "https";
        request.Response.AddHeader("Set-Cookie", "EmbyYTThumb=" + remote.ImageSession(user, token)
            + "; Path=/; HttpOnly; SameSite=Strict; Max-Age=1800" + (secure ? "; Secure" : ""));
        return null;
    }

    // A direct YouTube listing contains folders and videos. It can never
    // return a Person index record. Keep explicit person/ID queries on the
    // ordinary metadata path, including their current per-user witnesses.
    private static bool IsChannelPage(object dto, IReadOnlyDictionary<long, BaseItem> inventory)
    {
        if (dto is not BaseItemsRequest query || query.Recursive || !long.TryParse(query.ParentId, out var parent)
            || !string.IsNullOrEmpty(query.Ids) || _channels == null
            || (!string.IsNullOrEmpty(query.IncludeItemTypes) && query.IncludeItemTypes
                .Split(',', StringSplitOptions.TrimEntries).Contains("Person", StringComparer.OrdinalIgnoreCase)))
            return false;
        var item = inventory.TryGetValue(parent, out var value) ? value : _library!.GetItemById(parent);
        return item is Channel root && YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, root);
    }

    private static PersonalRootPage? PreparePersonalRoot(Remote remote, User user, object dto, IRequest request,
        IReadOnlyDictionary<long, BaseItem> inventory, HashSet<long> denied)
    {
        if (dto is not BaseItemsRequest query || !long.TryParse(query.ParentId, out var parent)
            || query.Recursive || query.IsFolder == false || !string.IsNullOrEmpty(query.Ids)
            || !string.IsNullOrEmpty(query.IncludeItemTypes) && !query.IncludeItemTypes.Split(',').Contains("Folder", StringComparer.OrdinalIgnoreCase)
            || denied.Contains(parent) || remote.For(user.Id) is not { } tree || _channels == null) return null;
        var item = inventory.TryGetValue(parent, out var source) ? source : _library!.GetItemById(parent);
        if (item is not Channel root || !YouTubeFolderWatchStateSynchronizer.OwnsChannel(_channels, root)) return null;
        var info = _authorization!.GetAuthorizationInfo(request);
        if ((query.UserId != Guid.Empty && query.UserId != user.Id)
            || !RequestMatchesPrincipal(request, user.Id, user.InternalId, info.Token))
            throw new ResourceNotFoundException("Items not found.");
        if (!remote.Allowed(tree, user, root)) return null;
        remote.Root = root;
        var imageTag = AuthorizeImages(remote, tree, request, user, info.Token, info.Client);
        var watch = new WatchState(tree, remote.ReadWatch(tree));
        var folders = tree.Items.Values.Where(n => n.Parent == null && Matches(n, query.SearchTerm))
            .Select(n => (Item: ToItem(n, root, watch, imageTag: imageTag), n.ChannelId))
            .Where(f => MatchesPlayed(f.Item, query)).ToArray();
        if (folders.Length == 0) return null;
        var page = new PersonalRootPage(dto, () => remote.Allowed(tree, user, root), folders, inventory,
            query.StartIndex ?? 0, query.Limit, query.SortBy ?? "", Descending(query));
        // Let Emby apply its normal access controls and filtering. Only the
        // direct YouTube root needs paging after merging personal folders.
        query.StartIndex = 0;
        query.Limit = null;
        return page;
    }

    private static void AddPersonalFolders(object __0, ref QueryResult<BaseItemDto> __result)
    {
        if (Current.Value is not { Active: true, PersonalRoot: { } page } || !ReferenceEquals(page.Request, __0)) return;
        var shared = __result.Items;
        // Names are mutable and two different channels can use the same name.
        var sharedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in shared)
            if (long.TryParse(item.Id, out var key) && page.Inventory.TryGetValue(key, out var stored)
                && stored.ExternalId is { } external && external.StartsWith("channel_x_", StringComparison.Ordinal))
                sharedIds.Add(external["channel_x_".Length..]);
        var folders = page.Folders.Where(folder => !sharedIds.Contains(folder.ChannelId)).Select(folder => folder.Item);
        __result = Page(shared.Concat(folders),
            page.Start, page.Limit, page.Sort, page.Descending);
    }
    private static bool Matches(Remote.Node node, string? search) => string.IsNullOrWhiteSpace(search)
        || node.Name.Contains(search, StringComparison.OrdinalIgnoreCase);
    private static bool Descending(BaseItemsRequest query) =>
        query.SortOrder?.StartsWith("Descending", StringComparison.OrdinalIgnoreCase) == true;
    private static QueryResult<BaseItemDto> Page(IEnumerable<BaseItemDto> items, int start, int? limit, string? sort, bool descending)
    {
        var sorted = sort?.Split(',')[0].ToLowerInvariant() switch
        {
            "sortname" or "name" => items.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            "premieredate" or "datecreated" => items.OrderBy(x => x.PremiereDate ?? x.DateCreated),
            "runtimeticks" => items.OrderBy(x => x.RunTimeTicks),
            _ => items
        };
        var all = (descending && !ReferenceEquals(sorted, items) ? sorted.Reverse() : sorted).ToArray();
        return new() { TotalRecordCount = all.Length, Items = all.Skip(start).Take(limit ?? int.MaxValue).ToArray() };
    }

    // Emby Web uses ticks for Resume and a separate percentage for the bar.
    internal static void SetResume(UserItemDataDto data, long position, long duration)
    {
        data.PlaybackPositionTicks = position;
        data.PlayedPercentage = position > 0 && position < duration ? 100d * position / duration : null;
    }

    private sealed record WatchState(Remote.Tree Tree, PersonalYouTubeStore.WatchData Data)
    {
        private Dictionary<string, HashSet<string>>? Marks => Data.Marks;
        internal bool VideoPlayed(Remote.Node node) =>
            Marks?.GetValueOrDefault(node.ChannelId)?.Contains(node.Id) == true;

        internal UserItemDataDto For(Remote.Node node)
        {
            var data = new UserItemDataDto { ItemId = node.Id, Key = node.Id };
            if (node.Video != null)
                data.Played = VideoPlayed(node);
            else
            {
                var watched = Marks?.GetValueOrDefault(node.ChannelId);
                var remaining = Tree.Videos[node.ChannelId].Count(id => watched?.Contains(id) != true);
                data.UnplayedItemCount = remaining;
                data.Played = node.Children > 0 && remaining == 0;
            }
            data.PlayCount = data.Played ? 1 : 0;
            if (node.Video != null && Data.Progress?.GetValueOrDefault(node.Id) is { } progress)
            {
                data.PlayCount = Math.Max(data.PlayCount.GetValueOrDefault(), progress.Count);
                SetResume(data, progress.Position, node.Video.RunTimeTicks.GetValueOrDefault());
            }
            return data;
        }
    }

    private static bool MatchesPlayed(BaseItemDto item, BaseItemsRequest query)
    {
        if (query.IsPlayed.HasValue && query.IsPlayed != item.UserData.Played) return false;
        var excluded = item.UserData.Played ? "IsUnplayed" : "IsPlayed";
        return query.Filters?.Split(',', StringSplitOptions.TrimEntries).Contains(excluded, StringComparer.OrdinalIgnoreCase) != true;
    }

    internal static IEnumerable<UserItemDataDto> ChangedRows(Remote.Tree tree, PersonalYouTubeStore.WatchData data,
        IEnumerable<string> changed)
    {
        var watch = new WatchState(tree, data);
        var parents = new HashSet<string>();
        foreach (var id in changed)
        {
            if (!tree.Items.TryGetValue(id, out var node) || node.Video == null) continue;
            yield return watch.For(node);
            if (node.Parent != null) parents.Add(node.Parent);
        }
        foreach (var id in parents)
            if (tree.Items.TryGetValue(id, out var folder)) yield return watch.For(folder);
    }

    // The tree is shared between the owner's devices. Never rewrite its
    // cached source when adapting a response for the TV.
    private static MediaSourceInfo[] PersonalSources(ChannelItemInfo video, bool androidTv) =>
        androidTv ? new[] { YouTubeChannel.MakeWatchSource(video.ProviderIds["YouTube"], androidTv: true) }
                  : video.MediaSources.ToArray();

    private static BaseItemDto ToItem(Remote.Node node, Channel root, WatchState watch, bool androidTv = false,
        PersonalYouTubeTv? tv = null, Func<string, string>? imageTag = null)
    {
        var video = node.Video;
        var sources = video == null ? null :
            tv?.Supports(node) == true ? new[] { PersonalYouTubeTv.Source(node) } : PersonalSources(video, androidTv);
        var rootId = root.InternalId.ToString(CultureInfo.InvariantCulture);
        return new() {
            Id = node.Id, ServerId = _serverId, ParentId = node.Parent ?? rootId, ChannelId = rootId, ChannelName = root.Name,
            Name = node.Name, SortName = node.Name, Type = video == null ? "Folder" : "Video", IsFolder = video == null,
            ChildCount = node.Children,
            MediaType = video == null ? null : "Video",
            MediaSources = sources, Path = sources?[0].Path,
            ProviderIds = video?.ProviderIds, Overview = video?.Overview?.Replace("<", "&lt;").Replace(">", "&gt;"), RunTimeTicks = video?.RunTimeTicks,
            PremiereDate = video?.PremiereDate, DateCreated = video?.DateCreated, ProductionYear = video?.ProductionYear,
            PrimaryImageAspectRatio = video == null ? 1.0 : 16.0 / 9,
            ImageTags = node.Image == null ? new() : new() { [ImageType.Primary] = imageTag?.Invoke(node.Id) ?? node.Id },
            SupportsSync = false, CanDelete = false, CanDownload = false, SupportsResume = video != null && watch.Tree.Identity.HistoryLink != Guid.Empty,
            UserData = watch.For(node)
        };
    }

    internal static async Task<(byte[] Bytes, string Mime)?> ReadImage(HttpClient client,
        IEnumerable<string?> candidates, CancellationToken token)
    {
        foreach (var url in candidates.Select(YouTubeBrand.Image).OfType<string>().Distinct())
        {
            try
            {
                using var response = await client.GetAsync(url, token).ConfigureAwait(false);
                var mime = response.Content.Headers.ContentType?.MediaType;
                if (response.IsSuccessStatusCode && mime is "image/jpeg" or "image/png" or "image/webp")
                    return (await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), mime);
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        return null;
    }

    private const string MarkPlayed = "Emby.Server.MediaEncoding.Api.MarkPlayedItem";
    private const string MarkUnplayed = "Emby.Server.MediaEncoding.Api.MarkUnplayedItem";

    // Only handle this plugin's virtual nodes on explicit routes. No
    // network or profile reads on unrelated views, home rows or native items.
    private static bool TryPersonalItem(Remote remote, object dto, IRequest request, ref Task<object> result)
    {
        var route = dto.GetType().FullName;
        var query = dto as BaseItemsRequest;
        var selected = route switch {
            "Emby.Api.UserLibrary.GetItems" => string.IsNullOrEmpty(query?.ParentId) ? query?.Ids : query.ParentId,
            "Emby.Api.UserLibrary.GetItem" or "Emby.Api.Library.GetAncestors" or "Emby.Api.Images.GetItemImage"
                or MarkPlayed or MarkUnplayed
                or "Emby.Server.MediaEncoding.Api.GetPlaybackInfo" or "Emby.Server.MediaEncoding.Api.GetPostedPlaybackInfo"
                => dto.GetType().GetProperty("Id")?.GetValue(dto) as string,
            "Emby.Api.UserLibrary.GetGenres" or "Emby.Api.UserLibrary.GetStudios" or "Emby.Api.UserLibrary.GetTags"
                or "Emby.Api.UserLibrary.GetOfficialRatings" or "Emby.Api.UserLibrary.GetYears" or "Emby.Api.UserLibrary.GetContainers"
                => request.QueryString["ParentId"],
            _ => null
        };
        if (string.IsNullOrEmpty(selected) || selected[0] != '8' || !Remote.Virtual(selected.Split(',')[0])) return false;
        result = ServePersonal(remote, dto, request, route!, selected);
        return true;
    }

    private static async Task<object> ServePersonal(Remote remote, object dto, IRequest request, string route, string selected)
    {
        static Exception Missing() => new ResourceNotFoundException("Item not found.");
        var info = _authorization!.GetAuthorizationInfo(request);
        var user = info.User;
        var token = info.Token;
        var imageRequest = route == "Emby.Api.Images.GetItemImage";
        if (imageRequest && user == null && string.IsNullOrEmpty(token)
            && string.IsNullOrEmpty(request.Headers["Authorization"]))
        {
            var cookies = request.Headers["Cookie"];
            (user, token) = remote.ImagePrincipal(cookies);
            if (user == null && cookies?.Contains("EmbyYTThumb=", StringComparison.Ordinal) != true
                && !selected.Contains(',') && request.PathInfo.EndsWith("/Images/Primary", StringComparison.OrdinalIgnoreCase))
                (user, token) = remote.TvImagePrincipal(request.QueryString["Tag"], selected, request.RemoteIp?.ToString());
        }
        if (user == null || remote.Root is not { } root || remote.For(user.Id) is not { } tree
            || !RequestMatchesPrincipal(request, user.Id, user.InternalId, token)) throw Missing();
        var subject = dto.GetType().GetProperty("UserId")?.GetValue(dto)?.ToString();
        if (!string.IsNullOrEmpty(subject) && (!Guid.TryParse(subject, out var id) || id != Guid.Empty && id != user.Id)) throw Missing();
        var playback = route is "Emby.Server.MediaEncoding.Api.GetPlaybackInfo" or "Emby.Server.MediaEncoding.Api.GetPostedPlaybackInfo";
        bool Allowed() => (!playback || user.Policy.EnableMediaPlayback) && UserTokenActive(token, user.InternalId)
            && remote.Allowed(tree, user, root);
        if (!Allowed()) throw Missing();
        Remote.Node Find(string key) => tree.Items.TryGetValue(key, out var item) ? item : throw Missing();
        var androidTv = YouTubeChannel.IsAndroidTvClient(info.Client);
        var tv = PersonalYouTubeTv.SupportsClient(info.Client) ? remote.Tv : null;
        var imageTag = route is "Emby.Api.UserLibrary.GetItems" or "Emby.Api.UserLibrary.GetItem"
            ? AuthorizeImages(remote, tree, request, user, token, info.Client) : null;
        WatchState? watch = null;
        BaseItemDto Item(Remote.Node item) => ToItem(item, root, watch ??= new(tree, remote.ReadWatch(tree)), androidTv, tv, imageTag);
        var headers = new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" };
        object Json<T>(T value) where T : class => _results!.GetResult(request, value, headers);
        var node = Find(selected.Split(',')[0]);
        object writer;
        if (route is MarkPlayed or MarkUnplayed)
        {
            if (selected != node.Id || !Guid.TryParse(subject, out var owner) || owner != user.Id) throw Missing();
            var marks = remote.SetPlayed(tree, node, route == MarkPlayed, request.CancellationToken) ?? throw Missing();
            writer = Json(new WatchState(tree, new(marks, null)).For(node));
        }
        else if (route == "Emby.Api.UserLibrary.GetItems" && dto is BaseItemsRequest query)
        {
            if (node.Video == null && remote.History is { } sync) _ = sync.Channel(user.Id);
            var nodes = string.IsNullOrEmpty(query.ParentId) ? selected.Split(',').Select(Find)
                : tree.Items.Values.Where(n => n.Parent == node.Id);
            var rows = nodes.Where(n => Matches(n, query.SearchTerm)).Select(Item)
                .Where(item => MatchesPlayed(item, query));
            writer = Json(Page(rows, query.StartIndex ?? 0, query.Limit, query.SortBy, Descending(query)));
        }
        else if (route == "Emby.Api.UserLibrary.GetItem")
        {
            if (node.Video != null && remote.History is { } history)
            {
                _ = history.Detail(user.Id, node.Video.ProviderIds["YouTube"], node.Video.RunTimeTicks.GetValueOrDefault());
            }
            var detail = Item(node);
            if (node.Video != null)
            {
                detail.UserData.LastPlayedDate = remote.LastStart(tree, node);
                detail.SeriesName = node.Brand?.Name ?? node.Details?.Author;
                if (!androidTv && tv == null && node.Image != null)
                {
                    detail.BackdropImageTags = new[] { node.Id };
                    // Only the large detail poster needs the full-size image.
                    // Keep grids and signed Android TV thumbnail tags unchanged.
                    if (node.Details?.LargeImage != null) detail.ImageTags[ImageType.Primary] = "detail-" + node.Id;
                }
            }
            writer = Json(detail);
        }
        else if (route == "Emby.Api.Library.GetAncestors")
        {
            var ancestors = new List<BaseItemDto>();
            if (node.Parent != null) ancestors.Add(Item(Find(node.Parent)));
            ancestors.Add(new() { Id = root.InternalId.ToString(CultureInfo.InvariantCulture), ServerId = _serverId,
                Type = "Channel", IsFolder = true, Name = root.Name });
            writer = Json(ancestors.ToArray());
        }
        else if (playback && node.Video != null)
        {
            var playbackId = Guid.NewGuid().ToString("N");
            var sources = tv?.Supports(node) == true
                ? new[] { tv.Open(tree, node, playbackId, user, token!) }
                : PersonalSources(node.Video, androidTv);
            remote.History?.Issue(tree.Identity, playbackId, node.Video.ProviderIds["YouTube"],
                node.Video.RunTimeTicks.GetValueOrDefault(), node.ChannelId, node.Id);
            writer = Json(new PlaybackInfoResponse { MediaSources = sources, PlaySessionId = playbackId });
        }
        else if (imageRequest)
        {
            var backdrop = dto.GetType().GetProperty("Type")?.GetValue(dto)?.ToString() == "Backdrop";
            var large = backdrop || request.QueryString["Tag"] == "detail-" + node.Id;
            var candidates = new[] { backdrop ? node.Brand?.Banner : null, large ? node.Details?.LargeImage : null, node.Image };
            var image = await ReadImage(remote.ImageClient ?? Images, candidates, request.CancellationToken).ConfigureAwait(false);
            if (image == null) throw Missing();
            writer = _results!.GetResult(request, image.Value.Bytes, image.Value.Mime, headers);
        }
        else if (!playback) writer = Json(new QueryResult<BaseItemDto> { Items = Array.Empty<BaseItemDto>() });
        else throw Missing();
        RegisterWriter(writer, user.Id, Allowed);
        return writer;
    }
}
