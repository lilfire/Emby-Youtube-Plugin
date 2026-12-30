using MediaBrowser.Controller.Channels;
using System.Text.Json;

namespace Emby.YouTubePlugin;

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
