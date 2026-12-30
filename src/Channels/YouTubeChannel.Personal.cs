using MediaBrowser.Controller.Channels;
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
