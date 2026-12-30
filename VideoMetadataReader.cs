using System.Globalization;
using System.Text.Json;

namespace Emby.YouTubePlugin;

// Read video details identically for shared enrichment, trending and personal listings.
// The caller decides where the result may be cached.
internal static class VideoMetadataReader
{
    internal static (bool Likes, bool Comments) DisplayOptions(PluginConfiguration? options) =>
        (options?.ShowLikeCount == true, options?.ShowCommentCount == true);

    internal static (string? Overview, DateTime? Premiere, YouTubeVideoDetails Details) Read(
        JsonElement video, (bool Likes, bool Comments) display)
    {
        var description = YouTubeApi.GetNestedString(video, "snippet", "description");
        var premiere = YouTubeApi.ParsePublishedAt(YouTubeApi.GetNestedString(video, "snippet", "publishedAt"));
        var stats = EngagementStats(video, display);
        string? overview = string.IsNullOrWhiteSpace(description) ? null : description;
        if (stats.Length > 0) overview = overview == null ? stats : stats + "\n\n" + overview;
        return (overview, premiere, YouTubeVideoDetails.Read(video, stats));
    }

    // Native TV clients do not always have fonts for emoji.
    private static string EngagementStats(JsonElement video, (bool Likes, bool Comments) display)
    {
        if (!video.TryGetProperty("statistics", out var stats)) return string.Empty;
        var parts = new List<string>(3);
        void Append(string name, string label)
        {
            if (long.TryParse(YouTubeApi.GetString(stats, name), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var count) && count >= 0)
                parts.Add(count.ToString("N0", CultureInfo.InvariantCulture) + " " + label);
        }

        Append("viewCount", "views");
        if (display.Likes) Append("likeCount", "likes");
        if (display.Comments) Append("commentCount", "comments");
        return string.Join(" | ", parts);
    }

    internal static bool BlockedInRegion(JsonElement video, string? region)
    {
        if (string.IsNullOrEmpty(region)
            || !video.TryGetProperty("contentDetails", out var details) || details.ValueKind != JsonValueKind.Object
            || !details.TryGetProperty("regionRestriction", out var restrictions)
            || restrictions.ValueKind != JsonValueKind.Object) return false;

        bool IncludesRegion(JsonElement countries) => countries.EnumerateArray()
            .Any(item => string.Equals(item.GetString(), region, StringComparison.OrdinalIgnoreCase));

        if (restrictions.TryGetProperty("blocked", out var blocked)
            && blocked.ValueKind == JsonValueKind.Array && IncludesRegion(blocked)) return true;
        return restrictions.TryGetProperty("allowed", out var allowed)
            && allowed.ValueKind == JsonValueKind.Array && !IncludesRegion(allowed);
    }
}
