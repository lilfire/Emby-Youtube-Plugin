using System.Text.Json;
using System.Collections.Concurrent;

namespace Emby.YouTubePlugin;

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
