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
    internal static async Task<List<ChannelItemInfo>> MapPersonalVideosAsync(JsonDocument details,
        HashSet<string> playable, bool hideShorts, HttpClient? probeClient, CancellationToken token)
    {
        var videos = ExtractTrendingVideos(details, personal: true);
        videos.RemoveAll(item => !playable.Contains(item.ProviderIds["YouTube"])
            || item.Id.StartsWith(LivePrefix, StringComparison.Ordinal));
        if (hideShorts)
        {
            // Untagged Shorts must be classified before the per-channel limit is applied.
            await ApplyShortsProbeUpgradeAsync(videos, token, removeUnknown: true,
                personalProbeClient: probeClient ?? ShortsProbeHttp).ConfigureAwait(false);
            videos.RemoveAll(item => item.Id.StartsWith(ReelPrefix, StringComparison.Ordinal));
        }
        return videos;
    }
}

internal sealed partial class PersonalYouTubeCatalog
{
    internal async Task<ChannelItemInfo[]> DetailsAsync(PersonalYouTubeStore.Prepared snapshot,
        Page page, PluginConfiguration options, CancellationToken token)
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
        var videos = await YouTubeChannel.MapPersonalVideosAsync(details, playable,
            snapshot.HideShorts || !options.ShortsEnabled, ReferenceEquals(_client, Client) ? null : _client, token)
            .ConfigureAwait(false);
        var mapped = videos.ToDictionary(item => item.ProviderIds["YouTube"], StringComparer.Ordinal);
        return ids.Where(mapped.ContainsKey).Select(id => mapped[id]).ToArray();
    }
}

// Emby indexes IChannel globally (including background calls without a
// user). Keep the personal tree out of that index, its caches and searches.
// Only authenticated browse requests can project nodes into the public root.
internal sealed class PersonalYouTubeRemote
{
    internal sealed record Node(string Id, string? Parent, string Name, string? Image, ChannelItemInfo? Video,
        string ChannelId, int? Children = null);
    internal sealed record Tree(PersonalYouTubeStore.Prepared Identity, Dictionary<string, Node> Items)
    {
        internal ILookup<string, string> Videos { get; } = Items.Values.Where(n => n.Video != null)
            .ToLookup(n => n.ChannelId, n => n.Id);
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
    internal void Invalidate(Guid owner, long revision)
    {
        if (_trees.TryGetValue(owner, out var tree) && tree.Identity.Revision != revision)
            _trees.TryRemove(new KeyValuePair<Guid, Tree>(owner, tree));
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
        var items = new Dictionary<string, Node>(StringComparer.Ordinal);
        // A refresh of an unchanged generation keeps serving the complete
        // previous list until the replacement is ready.
        var previous = For(owner);
        var replacing = previous?.Identity.GenerationId == snapshot.GenerationId;
        if (onlyChannels != null)
        {
            if (!replacing || !onlyChannels.IsSubsetOf(snapshot.Channels))
                throw new OperationCanceledException();
            foreach (var pair in previous!.Items)
                if (!onlyChannels.Contains(pair.Value.ChannelId)) items.Add(pair.Key, pair.Value);
        }
        var limit = Limit;
        var done = items.Values.Count(node => node.Video != null);
        Exception? failure = null;
        foreach (var channel in snapshot.Channels)
        {
            if (onlyChannels != null && !onlyChannels.Contains(channel)) continue;
            token.ThrowIfCancellationRequested();
            var user = _users.GetUserById(owner.ToString("N"));
            if (user == null || user.Policy.IsDisabled || !_store.IsCurrent(snapshot)) throw new OperationCanceledException();
            progress(done, snapshot.Channels.Length * limit);
            var folder = Id(snapshot.GenerationId, channel);
            var videos = new Dictionary<string, Node>(StringComparer.Ordinal);
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            string? next = null, name = null, thumbnail = null;
            try
            {
                do
                {
                    var page = await _catalog.ReadPageAsync(snapshot, channel, next, token).ConfigureAwait(false);
                    name ??= page.Name;
                    thumbnail ??= page.Thumbnail;
                    foreach (var video in await _catalog.DetailsAsync(snapshot, page, _options, token).ConfigureAwait(false))
                    {
                        var id = Id(snapshot.GenerationId, channel + "/" + video.ProviderIds["YouTube"]);
                        videos.TryAdd(id, new(id, folder, video.Name, video.ImageUrl, video, channel));
                        if (videos.Count == limit) break;
                    }
                    next = page.NextPageToken;
                    if (videos.Count < limit && next != null && !tokens.Add(next))
                        throw new InvalidDataException("Repeated YouTube page token.");
                } while (videos.Count < limit && next != null && tokens.Count < 10);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or PersonalYouTubeJobFailure)
            {
                failure ??= error;
                if (error is PersonalYouTubeJobFailure { Code: "YouTubeQuotaExceeded" or "YouTubeKeyRejected"
                    or "PersonalUnitLimit" or "QuotaStartsTomorrow" or "QuotaUnavailable" }) throw;
                continue; // Never publish a failed channel's first pages.
            }
            if (videos.Count == 0) continue;
            items.Add(folder, new(folder, null, name ?? channel, thumbnail, null, channel, videos.Count));
            foreach (var pair in videos) items.Add(pair.Key, pair.Value);
            done += videos.Count;
            if (replacing) continue;
            // Publish each non-empty channel independently and atomically.
            var tree = new Tree(snapshot with { ApiKey = null }, new(items, StringComparer.Ordinal));
            token.ThrowIfCancellationRequested();
            if (!_store.PublishIfCurrent(snapshot, () => _trees[owner] = tree)) throw new OperationCanceledException();
        }
        if (failure != null) throw failure;
        token.ThrowIfCancellationRequested();
        if ((replacing || done == 0) && !_store.PublishIfCurrent(snapshot, () =>
                _trees[owner] = new Tree(snapshot with { ApiKey = null }, items)))
            throw new OperationCanceledException();
        if (done == 0 && !replacing) throw new PersonalYouTubeJobFailure("NoVideosFound");
        return done;
    }
}
