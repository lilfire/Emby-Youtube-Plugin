using System.Collections.Concurrent;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Only shared channel scans populate the shared caches. Personal details
// live on the same owner-scoped nodes as their watch sources.
internal sealed record YouTubeBrand(string? Name, string? Avatar, string? Banner, long? Subscribers)
{
    internal static YouTubeBrand Read(JsonElement channel)
    {
        string? banner = null;
        if (channel.TryGetProperty("brandingSettings", out var branding) && branding.ValueKind == JsonValueKind.Object)
            banner = YouTubeApi.GetNestedString(branding, "image", "bannerExternalUrl");
        var hidden = YouTubeApi.GetNestedString(channel, "statistics", "hiddenSubscriberCount");
        return new(YouTubeApi.GetNestedString(channel, "snippet", "title"),
            Image(YouTubeApi.GetBestThumbnail(channel)), Image(banner),
            !string.Equals(hidden, "true", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(YouTubeApi.GetNestedString(channel, "statistics", "subscriberCount"), out var count)
                && count >= 0 ? count : null);
    }

    internal static string? Image(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort
        && uri.UserInfo == "" && uri.Host is "i.ytimg.com" or "yt3.ggpht.com" or "yt3.googleusercontent.com"
            ? uri.AbsoluteUri : null;
}

internal sealed record YouTubeVideoDetails(string? Channel, string? Author, string? Language, string? Category,
    string? LargeImage, string Stats)
{
    internal static YouTubeVideoDetails Read(JsonElement video, string stats)
    {
        string? large = null;
        if (video.TryGetProperty("snippet", out var snippet) && snippet.ValueKind == JsonValueKind.Object
            && snippet.TryGetProperty("thumbnails", out var images) && images.ValueKind == JsonValueKind.Object)
            large = YouTubeBrand.Image(YouTubeApi.GetNestedString(images, "maxres", "url"));
        return new(YouTubeApi.GetNestedString(video, "snippet", "channelId"),
            YouTubeApi.GetNestedString(video, "snippet", "channelTitle"),
            YouTubeApi.GetNestedString(video, "snippet", "defaultAudioLanguage")
                ?? YouTubeApi.GetNestedString(video, "snippet", "defaultLanguage"),
            YouTubeApi.GetNestedString(video, "snippet", "categoryId"), large, stats);
    }
}

public partial class YouTubeChannel
{
    private static readonly ConcurrentDictionary<string, YouTubeBrand> SharedBrands = new(StringComparer.Ordinal);

    internal static void RememberSharedBrand(JsonElement channel)
    {
        if (YouTubeApi.GetString(channel, "id") is not { } id || !IsSupportedChannelId(id)) return;
        if (SharedBrands.Count >= MaxMetaCacheEntries && !SharedBrands.ContainsKey(id))
            foreach (var key in SharedBrands.Keys.Take(100)) SharedBrands.TryRemove(key, out _);
        SharedBrands[id] = YouTubeBrand.Read(channel);
    }

    internal static YouTubeBrand? SharedBrand(string? id) =>
        id != null && SharedBrands.TryGetValue(id, out var brand) ? brand : null;

    internal static YouTubeVideoDetails? SharedDetails(string externalId) =>
        MetaCache.TryGetValue(externalId, out var entry) ? entry.Details : null;
}
