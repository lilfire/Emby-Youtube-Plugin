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
