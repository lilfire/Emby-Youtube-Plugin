using System.Text.Json;
using Remote = Emby.YouTubePlugin.PersonalYouTubeRemote;

namespace Emby.YouTubePlugin;

internal sealed partial class YouTubeHistory
{
    private static JsonElement BrowseContents(JsonElement response, string? continuation)
    {
        if (continuation == null) return Field(response, "contents");
        var contents = Field(response, "continuationContents");
        if (contents.ValueKind == JsonValueKind.Undefined) contents = Field(response, "onResponseReceivedActions");
        return contents.ValueKind == JsonValueKind.Undefined ? Field(response, "onResponseReceivedEndpoints") : contents;
    }

    private void LogCounts(string counts)
    {
        try { LookupLog("[YT] History " + counts); }
        catch (Exception) { }
    }

    // The authenticated uploads playlist may have progress bars for videos
    // absent from the history feed. Only fill gaps in the current channel.
    // Keep this optional pass bounded and inside the existing per-user job.
    private async Task FillFromUploads(Feed f, Remote.Tree tree, CancellationToken ct)
    {
        var profile = f.Profile;
        var trace = new ReportTrace();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        var token = limit.Token;
        bool CurrentTree() => Current(f) && MatchingTree(profile) == tree;
        try
        {
            var watch = _store.ReadWatch(profile);
            for (var i = 0; i < 3 && f.UploadIndex < profile.Channels.Length; i++)
            {
                var channel = profile.Channels[f.UploadIndex++];
                var nodes = tree.Videos[channel].Select(id => tree.Items[id])
                    .Where(n => n.Video?.RunTimeTicks > 0)
                    .ToDictionary(n => n.Video!.ProviderIds["YouTube"]);
                bool Missing(Remote.Node n) => _store.NeedsHistoryRead(watch.Progress?.GetValueOrDefault(n.Id))
                    || (watch.Progress?.ContainsKey(n.Id) != true
                        && watch.Marks?.GetValueOrDefault(channel)?.Contains(n.Id) != true);
                var gaps = nodes.Values.Count(Missing);
                if (gaps == 0) continue;
                var observed = DateTimeOffset.UtcNow;
                var changes = new Dictionary<string, PersonalYouTubeStore.Checkpoint>();
                var seen = new HashSet<string>();
                var known = new HashSet<string>();
                var tokens = new HashSet<string>();
                string? next = null;
                // TV pages currently contain about 15 distinct uploads. Hidden
                // Shorts still take slots, so size the cap from the unfiltered list.
                var maxPages = Math.Clamp((tree.Listings[channel].All.Length + 14) / 15 + 1, 4, 11);
                int pages = 0, rows = 0;
                do
                {
                    token.ThrowIfCancellationRequested();
                    if (!CurrentTree()) return;
                    var response = await BrowseHistory(profile, CurrentTree, token, trace, next,
                        "VLUU" + channel.Substring(2)).ConfigureAwait(false);
                    var contents = BrowseContents(response, next);
                    pages++;
                    foreach (var row in Rows(contents))
                    {
                        rows++;
                        if (!nodes.TryGetValue(row.Video, out var node)) continue;
                        seen.Add(row.Video);
                        long length = node.Video!.RunTimeTicks!.Value;
                        var seconds = TimeSpan.FromTicks(length).TotalSeconds;
                        if (Row(row.Data, row.Video, seconds)?.Resolve(seconds) is not { } resume
                            || !known.Add(row.Video)) continue;
                        if (!Missing(node)) continue;
                        var ticks = TimeSpan.FromSeconds(resume.Seconds).Ticks;
                        changes.TryAdd(row.Video, new(channel, node.Id, ticks, ticks >= length * .95, resume.Estimated));
                    }
                    next = NextPage(contents);
                } while (seen.Count < nodes.Count && pages < maxPages && next != null && tokens.Add(next));

                token.ThrowIfCancellationRequested();
                if (!CurrentTree()) return;
                var eligible = new List<PersonalYouTubeStore.Checkpoint>();
                lock (_sync)
                lock (f)
                    foreach (var (id, checkpoint) in changes)
                        if (!f.Protected.Contains(id) && !Active(profile.OwnerUserId, id)) eligible.Add(checkpoint);
                var saved = _store.SaveBatch(profile, eligible, observed, onlyMissing: true);
                if (saved.Count != 0 && CurrentTree())
                    await NotifyChanges(profile, saved, Array.Empty<SharedItem>()).ConfigureAwait(false);
                LogCounts($"Uploads pages={pages} rows={rows} positions={known.Count} gaps={gaps} found={seen.Count} saved={saved.Count}");
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            LogLookup(trace, null, error);
            f.NextUploads = _now().AddMinutes(30);
        }
        if (f.UploadIndex >= profile.Channels.Length)
        {
            f.UploadIndex = 0;
            f.NextUploads = _now().AddDays(1);
        }
    }
}
