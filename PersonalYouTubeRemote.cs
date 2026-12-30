using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

public partial class YouTubeChannel
{
    // Use the same video DTO mapper and official watch sources as public
    // content. Personal responses must never populate the shared meta cache.
    internal static List<ChannelItemInfo> MapPersonalVideos(JsonDocument details, HashSet<string> playable,
        Dictionary<string, YouTubeVideoDetails>? detailsById = null, (bool Likes, bool Comments)? display = null)
    {
        var videos = ExtractTrendingVideos(details, personal: true, privateDetails: detailsById, display: display);
        videos.RemoveAll(item => !playable.Contains(item.ProviderIds["YouTube"])
            || item.Id.StartsWith(LivePrefix, StringComparison.Ordinal));
        return videos;
    }

    internal static async Task<ChannelItemInfo[]> WithoutShortsAsync(IEnumerable<ChannelItemInfo> videos,
        HttpClient? probeClient, CancellationToken token)
    {
        var regular = videos.Where(item => !item.Id.StartsWith(ReelPrefix, StringComparison.Ordinal)).ToList();
        await ApplyShortsProbeUpgradeAsync(regular, token, filterShorts: true,
            personalProbeClient: probeClient ?? ShortsProbeHttp).ConfigureAwait(false);
        return regular.ToArray();
    }

    // Keep known long videos available while untagged clips are being checked.
    internal static bool KnownRegular(ChannelItemInfo video) =>
        !video.Id.StartsWith(ReelPrefix, StringComparison.Ordinal) && video.RunTimeTicks > TimeSpan.FromSeconds(240).Ticks;
}

internal sealed partial class PersonalYouTubeCatalog
{
    internal Task<ChannelItemInfo[]> WithoutShortsAsync(IEnumerable<ChannelItemInfo> videos, CancellationToken token)
        => YouTubeChannel.WithoutShortsAsync(videos, ReferenceEquals(_client, Client) ? null : _client, token);

    internal async Task<ChannelItemInfo[]> DetailsAsync(PersonalYouTubeStore.Prepared snapshot,
        Page page, CancellationToken token, Dictionary<string, YouTubeVideoDetails>? detailsById = null,
        (bool Likes, bool Comments)? display = null)
    {
        if (page.Videos.Length == 0) return Array.Empty<ChannelItemInfo>();
        var ids = page.Videos.Select(v => v.Id).ToArray();
        using var details = await ReadAsync("videos?part=snippet,contentDetails,status,statistics,liveStreamingDetails&id="
            + string.Join(",", ids), snapshot, token).ConfigureAwait(false);
        var playable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in details.RootElement.GetProperty("items").EnumerateArray())
        {
            var id = YouTubeApi.GetString(entry, "id");
            if (id == null || !ids.Contains(id, StringComparer.Ordinal)
                || YouTubeApi.GetNestedString(entry, "snippet", "channelId") != page.ChannelId
                || YouTubeApi.GetNestedString(entry, "snippet", "liveBroadcastContent") is "upcoming" or "live"
                || !entry.TryGetProperty("status", out var status)
                || YouTubeApi.GetString(status, "privacyStatus") is not ("public" or "unlisted")
                || (status.TryGetProperty("embeddable", out var embed) && embed.ValueKind == JsonValueKind.False)) continue;
            playable.Add(id);
        }
        var videos = YouTubeChannel.MapPersonalVideos(details, playable, detailsById, display);
        var mapped = videos.ToDictionary(item => item.ProviderIds["YouTube"], StringComparer.Ordinal);
        return ids.Where(mapped.ContainsKey).Select(id => mapped[id]).ToArray();
    }
}

// Emby indexes IChannel globally (including background calls without a
// user). Keep the personal tree out of that index, its caches and searches.
// Only authenticated browse requests can project nodes into the public root.
internal sealed partial class PersonalYouTubeRemote
{
    internal sealed record Node(string Id, string? Parent, string Name, string? Image, ChannelItemInfo? Video,
        string ChannelId, int? Children = null, YouTubeBrand? Brand = null, YouTubeVideoDetails? Details = null);
    // A smaller display limit should not truncate the original cached views.
    internal readonly record struct ListingOptions(int Limit, (bool Likes, bool Comments) Display)
    {
        internal bool CanReuse(ListingOptions fetched, DateTimeOffset fetchedAt) =>
            fetched.Limit >= Limit && fetched.Display == Display && PersonalYouTubeStore.FreshListing(fetchedAt);
    }
    private ListingOptions Options => new(Limit, VideoMetadataReader.DisplayOptions(_options));

    // Retain at most one per-channel limit for each view. A null Regular list
    // has not been classified yet. An empty one has no visible videos.
    internal sealed record Listing(Node Folder, Node[] All, Node[]? Regular, ListingOptions FetchedWith)
    {
        internal DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;
    }
    internal sealed class Tree
    {
        internal PersonalYouTubeStore.Prepared Identity { get; }
        internal Dictionary<string, Listing> Listings { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Node> Items { get; } = new(StringComparer.Ordinal);
        internal ILookup<string, string> Videos { get; }

        internal Tree(PersonalYouTubeStore.Prepared snapshot, Dictionary<string, Listing> listings, int limit)
        {
            Identity = snapshot with { ApiKey = null };
            foreach (var channel in snapshot.Channels)
            {
                if (!listings.TryGetValue(channel, out var listing)) continue;
                Listings.Add(channel, listing);
                var videos = !snapshot.HideShorts ? listing.All : listing.Regular
                    ?? listing.All.Where(node => YouTubeChannel.KnownRegular(node.Video!)).ToArray();
                if (videos.Length == 0) continue;
                var count = Math.Min(limit, videos.Length);
                Items.Add(listing.Folder.Id, listing.Folder with { Children = count });
                foreach (var video in videos.Take(count)) Items.Add(video.Id, video);
            }
            Videos = Items.Values.Where(n => n.Video != null).ToLookup(n => n.ChannelId, n => n.Id);
        }
    }
    private readonly ConcurrentDictionary<Guid, Tree> _trees = new();
    private readonly PersonalYouTubeStore _store;
    private readonly PersonalYouTubeCatalog _catalog;
    private readonly PluginConfiguration _options;
    private readonly IUserManager _users;
    internal PersonalYouTubeRemote(PersonalYouTubeStore store, PersonalYouTubeCatalog catalog,
        PluginConfiguration options, IUserManager users)
    { _store = store; _catalog = catalog; _options = options; _users = users; }
    internal int Limit => YouTubeChannel.ClampVideos(_options.MaxChannelVideos);
    internal Channel? Root { get; set; }
    internal HttpClient? ImageClient { get; init; }
    internal PersonalYouTubeTv? Tv { get; init; }

    // Web thumbnails load without Emby headers. Bind them to a short-lived,
    // image-only cookie and recheck the original session before every read.
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, (User User, string Token, DateTime Expires)> _sessions = new();
    internal string ImageSession(User user, string token)
    {
        var now = DateTime.UtcNow;
        var handle = Convert.ToHexString(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(token)));
        foreach (var pair in _sessions)
            if (pair.Value.Expires <= now) _sessions.TryRemove(pair);
        _sessions[handle] = (user, token, now.AddMinutes(30));
        return handle;
    }
    internal (User? User, string? Token) ImagePrincipal(string? cookies)
    {
        const string prefix = "EmbyYTThumb=";
        foreach (var part in (cookies ?? "").Split(';', StringSplitOptions.TrimEntries))
            if (part.StartsWith(prefix, StringComparison.Ordinal) && _sessions.TryGetValue(part[prefix.Length..], out var session)
                && session.Expires > DateTime.UtcNow) return (session.User, session.Token);
        return default;
    }

    // Android TV's image loader echoes ImageTags.Primary but does not share
    // the API client's credentials. Keep the session lookup separate from
    // web cookies: the visible prefix must never work as an EmbyYTThumb.
    private sealed record TvImages(User User, string Token, long Revision, string Address, DateTime Expires);
    private readonly ConcurrentDictionary<string, TvImages> _tvImages = new();
    private string ImageMac(string value) => Convert.ToHexString(
        HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(value)), 0, 16);

    internal Func<string, string> TvImageTags(User user, string token, Tree tree, string address)
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _tvImages)
            if (pair.Value.Expires <= now) _tvImages.TryRemove(pair);
        // Stable cache tags within a ten-minute window. New requests cannot
        // extend an old tag's lifetime (20-30 minutes from issuance).
        var window = now.Ticks / TimeSpan.TicksPerMinute / 10;
        var expires = new DateTime((window + 3) * 10 * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        var revision = tree.Identity.Revision;
        var key = ImageMac(FormattableString.Invariant($"tv/{window}/{revision}/{user.Id:N}/{address}/{token}"));
        _tvImages.TryAdd(key, new(user, token, revision, address, expires));
        return id => key + ImageMac("primary/" + key + "/" + id);
    }

    internal (User? User, string? Token) TvImagePrincipal(string? tag, string id, string? address)
    {
        if (tag is not { Length: 64 } || !_tvImages.TryGetValue(tag[..32], out var session)
            || session.Expires <= DateTime.UtcNow || session.Address != address
            || For(session.User.Id)?.Identity.Revision != session.Revision
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(tag[32..]),
                Encoding.ASCII.GetBytes(ImageMac("primary/" + tag[..32] + "/" + id)))) return default;
        return (session.User, session.Token);
    }

    // Positive numeric identifiers, exactly representable by JS. Never
    // resolve these as native rows or derive ownership from an identifier.
    private static string Id(Guid generation, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(generation.ToString("N") + "/" + key));
        return (8000000000000000UL + System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(hash)
            % 1000000000000000UL).ToString(CultureInfo.InvariantCulture);
    }
    internal static bool Virtual(string? id) => id is { Length: 16 } && id[0] == '8'
        && id.All(c => c is >= '0' and <= '9');
    internal Tree? For(Guid owner) => _trees.TryGetValue(owner, out var tree) ? tree : null;
    internal Dictionary<string, HashSet<string>>? ReadPlayed(Tree tree) => _store.ReadPlayed(tree.Identity);
    internal Dictionary<string, HashSet<string>>? SetPlayed(Tree tree, Node node, bool played, CancellationToken token)
    {
        var videos = node.Video == null ? tree.Videos[node.ChannelId].ToArray() : new[] { node.Id };
        return _store.SetPlayed(tree.Identity, node.ChannelId, videos, played,
            () => ReferenceEquals(For(tree.Identity.OwnerUserId), tree), token);
    }
    internal DateTimeOffset? LastStart(Tree tree, Node node) =>
        _store.LastStart(tree.Identity, node.ChannelId, node.Id);

    internal void RecordStart(User user, string id)
    {
        if (Root is not { } root || For(user.Id) is not { } tree || !tree.Items.TryGetValue(id, out var node)
            || node.Video == null || !Allowed(tree, user, root)) return;
        _store.RecordStart(tree.Identity, node.ChannelId, node.Id, () => ReferenceEquals(For(user.Id), tree));
    }

    internal void Invalidate(Guid owner, long revision)
    {
        if (_trees.TryGetValue(owner, out var tree) && tree.Identity.Revision != revision)
            _trees.TryRemove(new KeyValuePair<Guid, Tree>(owner, tree));
    }
    // Called under the job monitor before retiring the old revision. Publish
    // only retained subscriptions, with the owner's new settings and no key.
    internal HashSet<string>? ReuseSaved(PersonalYouTubeStore.Prepared snapshot)
    {
        var owner = snapshot.OwnerUserId;
        var previous = For(owner);
        if (previous == null || previous.Identity.GenerationId != snapshot.GenerationId
            || previous.Identity.CollectionId != snapshot.CollectionId
            || previous.Identity.Revision != snapshot.Revision - 1) return null;
        var options = Options;
        var compatible = previous.Listings.Where(pair => options.CanReuse(pair.Value.FetchedWith, pair.Value.FetchedAt))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var retained = new Tree(snapshot, compatible, options.Limit);
        if (!_store.PublishIfCurrent(snapshot, () => _trees[owner] = retained)) return null;
        return snapshot.Channels.Except(retained.Listings.Keys, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
    }
    internal bool Allowed(Tree tree, User user, Channel root)
    {
        if (user.Id != tree.Identity.OwnerUserId || For(user.Id)?.Identity.Revision != tree.Identity.Revision
            || !ReferenceEquals(PersonalYouTubeJobs.Current?.Remote, this) || !_options.PersonalYouTubeAlphaEnabled
            || !_store.IsCurrent(tree.Identity)) return false;
        return ChannelAllowed(user, root) != null;
    }

    internal bool SharedAllowed(string item, string video, User user)
    {
        if (!ReferenceEquals(PersonalYouTubeJobs.Current?.Remote, this)
            || PersonalYouTubeItemListGate.SharedVideo(item, video) is not { } shared) return false;
        var live = ChannelAllowed(user, shared.Root);
        return live != null && shared.Item.IsVisible(live);
    }

    private User? ChannelAllowed(User user, Channel root)
    {
        var live = _users.GetUserById(user.Id.ToString("N"));
        return live != null && live.InternalId == user.InternalId && !live.Policy.IsDisabled
            && live.Policy.EnableMediaPlayback
            && !live.Policy.BlockUnratedItems.Contains(MediaBrowser.Model.Configuration.UnratedItem.ChannelContent)
            && (live.Policy.EnableAllChannels || live.Policy.EnabledChannels.Any(c => Guid.TryParse(c, out var id) && id == root.Id))
            && root.IsVisible(live) ? live : null;
    }

    internal IEnumerable<Tree> Subscriptions()
    {
        if (!_options.PersonalYouTubeAlphaEnabled) yield break;
        foreach (var tree in _trees.Values)
        {
            var user = _users.GetUserById(tree.Identity.OwnerUserId.ToString("N"));
            if (user != null && !user.Policy.IsDisabled && _store.IsCurrent(tree.Identity)) yield return tree;
        }
    }

    internal async Task<int> RefreshAsync(PersonalYouTubeStore.Prepared snapshot, Action<int,int> progress,
        CancellationToken token, HashSet<string>? onlyChannels = null)
    {
        var owner = snapshot.OwnerUserId;
        var listings = new Dictionary<string, Listing>(StringComparer.Ordinal);
        // A refresh of an unchanged generation keeps serving the complete
        // previous list until the replacement is ready.
        var previous = For(owner);
        var replacing = previous?.Identity.GenerationId == snapshot.GenerationId
            && previous.Identity.Revision == snapshot.Revision;
        var options = Options;
        var limit = options.Limit;
        void Publish()
        {
            token.ThrowIfCancellationRequested();
            var tree = new Tree(snapshot, listings, limit);
            if (!_store.PublishIfCurrent(snapshot, () => _trees[owner] = tree)) throw new OperationCanceledException();
        }
        if (onlyChannels != null)
        {
            if (!replacing || !onlyChannels.IsSubsetOf(snapshot.Channels))
                throw new OperationCanceledException();
            // Settings can change between queuing and running a partial refresh.
            onlyChannels = new HashSet<string>(onlyChannels, StringComparer.Ordinal);
            foreach (var (channel, listing) in previous!.Listings)
            {
                if (!options.CanReuse(listing.FetchedWith, listing.FetchedAt)) onlyChannels.Add(channel);
                if (!onlyChannels.Contains(channel)) listings.Add(channel, listing);
            }
        }
        var done = 0;
        var filtered = false;
        foreach (var (channel, listing) in listings.ToArray())
        {
            var visible = snapshot.HideShorts ? listing.Regular : listing.All;
            if (visible == null)
            {
                token.ThrowIfCancellationRequested();
                var regular = await _catalog.WithoutShortsAsync(listing.All.Select(n => n.Video!), token).ConfigureAwait(false);
                var allowed = regular.Select(video => video.Id).ToHashSet(StringComparer.Ordinal);
                visible = listing.All.Where(n => allowed.Contains(n.Video!.Id)).ToArray();
                listings[channel] = listing with { Regular = visible };
                Cache(snapshot, listings[channel], token);
                filtered = true;
            }
            done += Math.Min(visible.Length, limit);
        }
        if (filtered) Publish();
        if (onlyChannels is { Count: 0 }) return done;
        var adding = onlyChannels != null && !previous!.Listings.Keys.Any(onlyChannels.Contains);
        Exception? failure = null;
        foreach (var channel in snapshot.Channels)
        {
            if (onlyChannels != null && !onlyChannels.Contains(channel)) continue;
            token.ThrowIfCancellationRequested();
            var user = _users.GetUserById(owner.ToString("N"));
            if (user == null || user.Policy.IsDisabled || !_store.IsCurrent(snapshot)) throw new OperationCanceledException();
            progress(done, snapshot.Channels.Length * limit);
            Listing listing;
            try
            {
                listing = await FetchListingAsync(snapshot, channel, options, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or PersonalYouTubeJobFailure)
            {
                failure ??= error;
                if (error is PersonalYouTubeJobFailure { Code: "YouTubeQuotaExceeded" or "YouTubeKeyRejected"
                    or "PersonalUnitLimit" or "QuotaStartsTomorrow" or "QuotaUnavailable" }) throw;
                continue; // Never publish a failed channel's first pages.
            }
            Cache(snapshot, listing, token);
            listings.Add(channel, listing);
            done += (listing.Regular ?? listing.All).Length;
            // A failure in a later addition must not lose earlier successes.
            if (!replacing || adding) Publish();
        }
        if (failure != null) throw failure;
        if (replacing && !adding) Publish();
        if (done == 0 && !replacing) throw new PersonalYouTubeJobFailure("NoVideosFound");
        return done;
    }

    private async Task<Listing> FetchListingAsync(PersonalYouTubeStore.Prepared snapshot, string channel,
        ListingOptions options, CancellationToken token)
    {
        var limit = options.Limit;
        var folder = Id(snapshot.GenerationId, channel);
        var all = new Dictionary<string, Node>(StringComparer.Ordinal);
        var visible = snapshot.HideShorts ? new Dictionary<string, Node>(StringComparer.Ordinal) : all;
        YouTubeBrand? brand = null;
        var details = new Dictionary<string, YouTubeVideoDetails>(StringComparer.Ordinal);
        void Append(Dictionary<string, Node> target, IEnumerable<ChannelItemInfo> videos)
        {
            foreach (var video in videos)
            {
                if (target.Count == limit) break;
                var id = Id(snapshot.GenerationId, channel + "/" + video.ProviderIds["YouTube"]);
                if (!all.TryGetValue(id, out var node))
                    node = new(id, folder, video.Name, video.ImageUrl, video, channel,
                        Brand: brand, Details: details.GetValueOrDefault(video.ProviderIds["YouTube"]));
                target.TryAdd(id, node);
            }
        }

        string? name = null, thumbnail = null;
        await foreach (var page in _catalog.ReadPagesAsync(snapshot, channel, token).ConfigureAwait(false))
        {
            name ??= page.Name;
            thumbnail ??= page.Thumbnail;
            brand ??= page.Brand;
            details.Clear();
            var batch = await _catalog.DetailsAsync(snapshot, page, token, details, options.Display).ConfigureAwait(false);
            Append(all, batch);
            if (snapshot.HideShorts)
                Append(visible, await _catalog.WithoutShortsAsync(batch, token).ConfigureAwait(false));
            if (visible.Count >= limit) break;
        }
        return new(new(folder, null, name ?? channel, thumbnail, null, channel),
            all.Values.ToArray(), snapshot.HideShorts ? visible.Values.ToArray() : null, options);
    }
}
