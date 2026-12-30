using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Emby.YouTubePlugin;

internal sealed partial class PersonalYouTubeRemote
{
    // Store metadata only. Recreate virtual IDs and playback sources using
    // the installed plugin, without persisting sessions or Emby SDK objects.
    internal sealed record CachedVideo(string VideoId, string ItemId, string Title, string Author,
        string? Overview, DateTimeOffset? Premiere, long? Ticks, YouTubeVideoDetails? Details);
    internal sealed record CachedListing(DateTimeOffset FetchedAt, int Limit, bool Likes, bool Comments,
        string Name, string? Image, YouTubeBrand? Brand, CachedVideo[] Videos, int AllCount, int[]? Regular);

    private void Cache(PersonalYouTubeStore.Prepared snapshot, Listing listing, CancellationToken token)
    {
        // Filtering can fetch extra pages to fill the regular list. Preserve
        // both orders but store each description only once.
        var nodes = listing.All.Concat(listing.Regular ?? Array.Empty<Node>()).DistinctBy(n => n.Id).ToArray();
        var indices = nodes.Select((n, i) => (n.Id, i)).ToDictionary(pair => pair.Id, pair => pair.i);
        var videos = nodes.Select(n => {
            var video = n.Video!;
            return new CachedVideo(video.ProviderIds["YouTube"], video.Id, n.Name, video.SeriesName,
                video.Overview, video.PremiereDate, video.RunTimeTicks, n.Details);
        }).ToArray();
        var fetched = listing.FetchedWith;
        var data = new CachedListing(listing.FetchedAt, fetched.Limit, fetched.Display.Likes, fetched.Display.Comments,
            listing.Folder.Name, listing.Folder.Image, nodes.FirstOrDefault()?.Brand, videos, listing.All.Length,
            listing.Regular?.Select(n => indices[n.Id]).ToArray());
        _store.WriteListing(snapshot, listing.Folder.ChannelId, data, token);
    }

    internal HashSet<string>? Restore(PersonalYouTubeStore.Prepared snapshot, CancellationToken token)
    {
        var current = _store.Read(snapshot.OwnerUserId);
        if (current.Revision != snapshot.Revision || current.State != "Draft"
            || !current.Channels.SequenceEqual(snapshot.Channels, StringComparer.Ordinal))
            throw new OperationCanceledException();
        var listings = new Dictionary<string, Listing>(StringComparer.Ordinal);
        var options = Options;
        foreach (var channel in snapshot.Channels)
        {
            token.ThrowIfCancellationRequested();
            var data = _store.ReadListing(snapshot, channel, token);
            if (data == null) continue;
            var fetched = new ListingOptions(data.Limit, (data.Likes, data.Comments));
            if (!options.CanReuse(fetched, data.FetchedAt)) continue;

            var folder = Id(snapshot.GenerationId, channel);
            var nodes = data.Videos.Select(v => {
                var video = YouTubeChannel.CreateListedVideo(v.VideoId, v.ItemId, v.Title, v.Author,
                    v.Overview, v.Premiere, v.Ticks, YouTubeApi.GetStableVideoThumbnailUrl(v.VideoId, null),
                    isLive: false, personal: true);
                return new Node(Id(snapshot.GenerationId, channel + "/" + v.VideoId), folder,
                    v.Title, video.ImageUrl, video, channel, Brand: data.Brand, Details: v.Details);
            }).ToArray();
            listings[channel] = new Listing(new(folder, null, data.Name, data.Image, null, channel),
                nodes.Take(data.AllCount).ToArray(), data.Regular?.Select(i => nodes[i]).ToArray(), fetched)
                { FetchedAt = data.FetchedAt };
        }
        if (listings.Count == 0) return null;
        token.ThrowIfCancellationRequested();
        var tree = new Tree(snapshot, listings, options.Limit);
        if (!_store.PublishIfCurrent(snapshot, () => _trees[snapshot.OwnerUserId] = tree))
            throw new OperationCanceledException();
        return snapshot.Channels.Except(listings.Keys, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
    }
}

internal sealed partial class PersonalYouTubeStore
{
    private const int MaxListingBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan ListingLifetime = TimeSpan.FromDays(7);
    internal static bool FreshListing(DateTimeOffset fetchedAt)
    {
        var now = DateTimeOffset.UtcNow;
        return fetchedAt <= now && now - fetchedAt < ListingLifetime;
    }
    private string ListingDirectory(Guid owner) => Path.Combine(_root, "listings", owner.ToString("N"));
    private static string ListingFile(Guid generation, string channel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{generation:N}/{channel}"))) + ".bin";

    // Bind cache format and membership independently of the plugin version
    // and profile revision. Reordering channels or changing keys keeps data.
    private static byte[] ListingContext(Prepared snapshot, string channel) => Encoding.UTF8.GetBytes(
        $"youtube-listing/v1/{snapshot.OwnerUserId:N}/{snapshot.CollectionId:N}/{snapshot.GenerationId:N}/{channel}");

    private static bool CacheFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or CryptographicException or JsonException;

    internal void WriteListing(Prepared snapshot, string channel, PersonalYouTubeRemote.CachedListing data,
        CancellationToken token)
    {
        try
        {
            var plain = JsonSerializer.SerializeToUtf8Bytes(data);
            if (plain.Length > MaxListingBytes || !FreshListing(data.FetchedAt)) return;
            using var scope = _storage.Enter(token);
            if (CurrentDocument(snapshot)?.Current.Channels.Contains(channel) != true) return;
            var directory = ListingDirectory(snapshot.OwnerUserId);
            PersonalYouTubeStorage.CreateDirectory(directory);
            var path = Path.Combine(directory, ListingFile(snapshot.GenerationId, channel));
            PersonalYouTubeSyncLedger.NoLinks(path);
            var key = Key(false);
            try
            {
                var bytes = new byte[plain.Length + 28];
                RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
                using var aes = new AesGcm(key);
                aes.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16),
                    ListingContext(snapshot, channel));
                token.ThrowIfCancellationRequested();
                Replace(path, bytes);
                File.SetLastWriteTimeUtc(path, data.FetchedAt.UtcDateTime);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception error) when (CacheFailure(error))
        {
            YouTubeChannel.LogPublic("[YT] Personal listing cache write failed. Keeping the in-memory list.");
        }
    }

    internal PersonalYouTubeRemote.CachedListing? ReadListing(Prepared snapshot, string channel, CancellationToken token)
    {
        try
        {
            byte[] plain;
            using (_storage.Enter(token))
            {
                var path = Path.Combine(ListingDirectory(snapshot.OwnerUserId), ListingFile(snapshot.GenerationId, channel));
                PersonalYouTubeSyncLedger.NoLinks(path);
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 28 or > MaxListingBytes + 28) return null;
                var bytes = File.ReadAllBytes(path);
                plain = new byte[bytes.Length - 28];
                var key = Key(false);
                try
                {
                    using var aes = new AesGcm(key);
                    aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain,
                        ListingContext(snapshot, channel));
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            var data = JsonSerializer.Deserialize<PersonalYouTubeRemote.CachedListing>(plain);
            if (data == null || !FreshListing(data.FetchedAt)
                || data.Limit != YouTubeChannel.ClampVideos(data.Limit) || data.Videos == null
                || data.AllCount < 0 || data.AllCount > data.Limit || data.AllCount > data.Videos.Length
                || data.Videos.Length > 2 * data.Limit || data.Regular?.Length > data.Limit
                || data.Regular?.Any(i => i < 0 || i >= data.Videos.Length) == true
                || data.Videos.Any(v => v == null || v.Details?.Channel != channel)
                || data.Videos.Select(v => v.VideoId).Distinct().Count() != data.Videos.Length)
                return null;
            return data;
        }
        catch (Exception error) when (CacheFailure(error)) { return null; }
    }

    // Called under the same lock as profile commits and listing writes.
    // Recovery also removes interrupted writes and retries failed deletions.
    private void PruneListings(Document doc)
    {
        try
        {
            var directory = ListingDirectory(doc.OwnerUserId);
            PersonalYouTubeSyncLedger.NoLinks(directory);
            if (!Directory.Exists(directory)) return;
            var keep = doc.Current.Channels.Select(c => ListingFile(doc.Current.GenerationId, c)).ToHashSet();
            var cutoff = DateTime.UtcNow - ListingLifetime;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                PersonalYouTubeSyncLedger.NoLinks(path);
                if (!keep.Contains(Path.GetFileName(path)) || File.GetLastWriteTimeUtc(path) <= cutoff)
                    File.Delete(path);
            }
            if (keep.Count == 0) Directory.Delete(directory);
        }
        catch (Exception error) when (CacheFailure(error))
        {
            YouTubeChannel.LogPublic("[YT] Personal listing cleanup incomplete. Will retry on recovery.");
        }
    }
}
