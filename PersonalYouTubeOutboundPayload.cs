using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Emby.YouTubePlugin;

// Pure payload transformation. The caller supplies a fresh recipient-bound
// access resolver for each delivery. Never edits a native shared DTO.
internal static class PersonalYouTubeOutboundPayload
{
    private static readonly HashSet<string> NonItemFields = new(StringComparer.OrdinalIgnoreCase) {
        "ServerId", "UserId", "DeviceId", "SessionId", "PlaySessionId", "ControllingUserId", "InternalDeviceId",
        "UserInternalId", "MessageId", "ConsumerId", "LiveStreamId", "TranscodingId", "AppId", "PartyId", "JobId", "JobItemId" };
    private static readonly HashSet<string> ItemArrays = new(StringComparer.OrdinalIgnoreCase) {
        "ItemsAdded", "ItemsRemoved", "ItemsUpdated", "FoldersAddedTo", "FoldersRemovedFrom", "CollectionFolders" };
    private static readonly HashSet<string> AtomicControls = new(StringComparer.OrdinalIgnoreCase) {
        "Play", "Playstate", "GeneralCommand", "DisplayContent" };

    internal sealed record Result(bool Drop, bool Changed, string Json);
    internal static Result Filter(string name, string json, Func<string, bool> denied)
    {
        try
        {
            var root = JsonNode.Parse(json);
            var changed = false;
            // A rejected command must not become an empty/partial command
            // that still acts on, or discloses activity to, another device.
            if (AtomicControls.Contains(name) && ContainsDenied(root, null, denied)) return new(true, true, "");
            // An inaccessible playing/queued item removes the whole session,
            // including its position, device activity and transcoding status.
            if (name == "Sessions" && root is JsonArray sessions)
            {
                for (var i = sessions.Count - 1; i >= 0; i--)
                {
                    if (sessions[i] is not JsonObject session) continue;
                    // A studio is a separate metadata index, not the playback
                    // source. A server key has no personal index visibility.
                    // Drop the entire studio list (including names), then apply
                    // the normal session check to the item, queue and state.
                    if (session["NowPlayingItem"] is JsonObject item && item["Id"] != null
                        && item["Studios"] is JsonArray studios && ContainsDenied(studios, "Studios", denied))
                    {
                        item.Remove("Studios");
                        changed = true;
                    }
                    if (session.Any(pair => !pair.Key.Equals("Id", StringComparison.OrdinalIgnoreCase)
                        && ContainsDenied(pair.Value, pair.Key, denied))) { sessions.RemoveAt(i); changed = true; }
                }
            }
            else if (Prune(root, null, denied, ref changed)) return new(true, true, "");
            if (name == "LibraryChanged" && root is JsonObject library
                && !library.Any(pair => ItemArrays.Contains(pair.Key) && pair.Value is JsonArray array && array.Count > 0))
                return new(true, true, "");
            return new(false, changed, changed ? root?.ToJsonString() ?? "null" : json);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { return new(true, true, ""); }
    }
    private static bool ScalarDenied(JsonValue value, string? name, Func<string, bool> denied)
    {
        if (name != null && NonItemFields.Contains(name)) return false;
        var reference = name != null && (name.EndsWith("Id", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Ids", StringComparison.OrdinalIgnoreCase) || ItemArrays.Contains(name));
        if (value.TryGetValue<string>(out var text))
        {
            if (text.Length is 32 or 36 && Guid.TryParse(text, out _)) return denied(text);
            return reference && text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(denied);
        }
        return reference && value.TryGetValue<long>(out var number) && denied(number.ToString(CultureInfo.InvariantCulture));
    }
    internal static bool SectionItemDenied(string json, Func<string, bool> denied, Func<string, bool> pathDenied)
        => ContainsDenied(JsonNode.Parse(json), null, denied, pathDenied);
    private static bool ContainsDenied(JsonNode? node, string? name, Func<string, bool> denied,
        Func<string, bool>? pathDenied = null) => node switch {
        JsonValue value => ScalarDenied(value, name, denied)
            || pathDenied != null && value.TryGetValue<string>(out var text) && pathDenied(text),
        JsonArray array => array.Any(value => ContainsDenied(value, name, denied, pathDenied)),
        JsonObject value => value.Any(pair => ContainsDenied(pair.Value, pair.Key, denied, pathDenied)),
        _ => false
    };
    private static bool Prune(JsonNode? node, string? name, Func<string, bool> denied, ref bool changed)
    {
        if (node is JsonValue scalar) return ScalarDenied(scalar, name, denied);
        if (node is JsonArray array)
        {
            for (var i = array.Count - 1; i >= 0; i--)
                if (Prune(array[i], name, denied, ref changed)) { array.RemoveAt(i); changed = true; }
        }
        else if (node is JsonObject value)
        {
            foreach (var pair in value.ToArray())
            {
                var before = pair.Value is JsonArray list ? list.Count : -1;
                if (Prune(pair.Value, pair.Key, denied, ref changed)) return true;
                if (pair.Key == "Items" && pair.Value is JsonArray items && before > items.Count
                    && value["TotalRecordCount"] is JsonValue total && total.TryGetValue<long>(out var count))
                    value["TotalRecordCount"] = Math.Max(0, count - before + items.Count);
            }
        }
        return false;
    }
}
