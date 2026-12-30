using MediaBrowser.Controller.Channels;

namespace Emby.YouTubePlugin;

public partial class YouTubeChannel
{
    // Emby re-reads the entire root even with restrictTopLevelFolderId.
    // Reuse the last complete public root for the same configuration so an
    // upload cannot re-fetch siblings or start the personal full scan.
    private sealed record RootSnapshot(string Config, ChannelItemInfo[] Items);
    private static volatile RootSnapshot? _publicRoot;
    internal static readonly AsyncLocal<string?> Targeted = new();

    internal static HashSet<string> PublicFeeds(PluginConfiguration config)
    {
        var feeds = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(config.ApiKey)) return feeds;
        feeds.UnionWith(SplitConfiguredItems(config.SavedItems).Where(IsSupportedChannelId));
        // A normal root read also resolves configured handles to channel IDs.
        var root = _publicRoot;
        if (root?.Config == PluginEntryPoint.ComputeConfigHash(config))
        {
            foreach (var item in root.Items.Where(item => IsSavedChannelRootExternalId(item.Id)))
            {
                var id = item.Id[("channel" + FolderSeparator).Length..];
                if (IsSupportedChannelId(id)) feeds.Add(id);
            }
        }
        // The existing auto-refresh poll also catches removals and reordering.
        // Avoid scheduling the same playlist via both mechanisms.
        feeds.UnionWith(SplitConfiguredItems(config.SavedItems).Where(IsSupportedPublicPlaylistId));
        feeds.ExceptWith(SplitConfiguredItems(config.WatchLaterPlaylist));
        return feeds;
    }

    internal static string SourceFolder(string id) =>
        (IsSupportedChannelId(id) ? "channel" : "playlist") + FolderSeparator + id;

    private static async Task<ChannelItemResult> TargetRootAsync(PluginConfiguration config, CancellationToken token)
    {
        var root = _publicRoot;
        var id = Targeted.Value!;
        if (!PublicFeeds(config).Contains(id) && !SplitConfiguredItems(config.WatchLaterPlaylist).Contains(id))
            throw new InvalidOperationException("YouTube configuration changed.");
        // On a cold start Emby still requires a complete root. Only the
        // selected top-level folder will have its contents traversed.
        if (root == null || root.Config != PluginEntryPoint.ComputeConfigHash(config))
            return await BuildRootItemsAsync(config.ApiKey.Trim(), config, token).ConfigureAwait(false);
        var items = root.Items.ToList();
        if (IsSupportedPublicPlaylistId(id))
        {
            // An empty playlist may receive its first upload, or lose its last.
            var index = items.FindIndex(item => item.Id == SourceFolder(id));
            var replacement = new List<ChannelItemInfo>();
            if (SplitConfiguredItems(config.WatchLaterPlaylist).Contains(id))
                await AddWatchLaterFoldersAsync(replacement, config.ApiKey.Trim(),
                    new PluginConfiguration { WatchLaterPlaylist = id }, token).ConfigureAwait(false);
            else
                await AddSavedContentFoldersAsync(replacement, config.ApiKey.Trim(),
                    new PluginConfiguration { SavedItems = id }, token).ConfigureAwait(false);
            items.RemoveAll(item => item.Id == SourceFolder(id));
            items.InsertRange(index < 0 ? items.Count : index, replacement);
        }
        return ToResult(items);
    }

    internal static void InvalidateListing(string? folder)
    {
        if (folder == null) return;
        var parts = folder.Split(FolderSeparator, 2, StringSplitOptions.None);
        if (parts.Length != 2) return;
        var id = parts[1];
        if (parts[0] == "playlist" && IsSupportedPublicPlaylistId(id))
            YouTubeApi.InvalidateCacheContaining(id);
        if (parts[0].StartsWith("channel", StringComparison.Ordinal) && IsSupportedChannelId(id))
        {
            YouTubeApi.InvalidateCacheContaining("UU" + id[2..]);
            YouTubeApi.InvalidateCacheContaining(id);
            ShortsPageCache.TryRemove(id, out _);
            LiveStreamsPageCache.TryRemove(id, out _);
        }
    }
}
