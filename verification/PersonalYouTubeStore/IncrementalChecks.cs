using Emby.YouTubePlugin;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using System.Net;
using System.Reflection;
using System.Text.Json;

internal static class IncrementalChecks
{
    public class Users : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "GetUserById" ? new User { Id = Guid.Parse((string)args![0]!), Policy = new() } : null;
    }

    private sealed class Provider : HttpMessageHandler
    {
        internal readonly List<string> Calls = new();
        internal readonly List<string> Endpoints = new();
        internal bool Fail;
        internal bool ExtraPage;
        internal bool RepeatToken;
        internal Action? OnDetails;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var query = uri.Query.TrimStart('?').Split('&').Select(s => s.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            var endpoint = uri.Segments.Last();
            var letter = endpoint switch {
                "channels" => query["id"][2], "playlistItems" => query["playlistId"][2],
                "videos" => query["id"][0], _ => throw new InvalidOperationException()
            };
            var channel = "UC" + new string(letter, 22);
            Calls.Add(channel);
            Endpoints.Add(endpoint);
            if (endpoint == "videos") OnDetails?.Invoke();
            var secondPage = query.ContainsKey("pageToken") || query.GetValueOrDefault("id") == letter + "regular002";
            var ids = secondPage ? new[] { letter + "regular002" } : new[] { letter + "regular001", letter + "short00001" };
            object body = endpoint switch {
                "channels" when Fail => new { items = Array.Empty<object>() },
                "channels" => new { items = new[] { new { id = channel, snippet = new { title = "Channel " + letter },
                    contentDetails = new { relatedPlaylists = new { uploads = "UU" + channel[2..] } } } } },
                "playlistItems" => new { nextPageToken = ExtraPage && (!secondPage || RepeatToken) ? "more" : null, items = ids.Select(id => new { contentDetails = new { videoId = id },
                    snippet = new { channelId = channel, title = id, description = "" } }) },
                _ => new { items = ids.Select(id => new { id, status = new { privacyStatus = "public" },
                    statistics = new { viewCount = "32", likeCount = "11", commentCount = "7" },
                    snippet = new { channelId = channel, title = id == ids[0] ? id : "#Shorts" },
                    contentDetails = new { duration = id == ids[0] ? "PT10M" : "PT30S" } }) }
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }

    internal static async Task Run(string directory, Action<string, bool> check)
    {
        var store = new PersonalYouTubeStore(directory);
        var owner = Guid.NewGuid();
        var a = "UC" + new string('a', 22);
        var b = "UC" + new string('b', 22);
        var provider = new Provider();
        using var client = new HttpClient(provider);
        var catalog = new PersonalYouTubeCatalog(store, client) { ServerApiKey = () => "fixture-server" };
        var options = new PluginConfiguration();
        var remote = new PersonalYouTubeRemote(store, catalog, options, DispatchProxy.Create<IUserManager, Users>());
        using var jobs = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException())
            { Remote = remote, Catalog = catalog };
        PersonalYouTubeRemote.Tree Tree() => remote.For(owner)!;
        var calls = provider.Calls;
        var cachePath = Path.Combine(directory, "listings", owner.ToString("N"));
        string[] Files() => Directory.GetFiles(cachePath, "*.bin");
        async Task<PersonalYouTubeRemote.Tree> Restart(int expected, bool failRefresh = false)
        {
            calls.Clear();
            var fresh = new PersonalYouTubeStore(directory);
            var api = new PersonalYouTubeCatalog(fresh, client) { ServerApiKey = () => "fixture-server" };
            var restarted = new PersonalYouTubeRemote(fresh, api, options, DispatchProxy.Create<IUserManager, Users>());
            var cleaned = false;
            using var worker = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException(),
                (_, _) => { cleaned = true; return Task.CompletedTask; }) { Remote = restarted, Catalog = api };
            worker.Recover();
            await worker.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
            check("Recovered job runs lifecycle cleanup and publishes the real count", cleaned
                && worker.Read(owner).State == "Ready" && worker.Read(owner).TotalVideos == expected);
            if (failRefresh)
            {
                worker.Notify(owner);
                await worker.DrainAsync();
                check("Failed scheduled refresh keeps restored videos available", worker.Read(owner).State == "Failed"
                    && restarted.For(owner)!.Videos.Sum(group => group.Count()) == expected);
            }
            return restarted.For(owner)!;
        }

        async Task Save(string[] channels, string? key = null, bool? hide = null, bool force = false, bool clear = false)
        {
            calls.Clear();
            provider.Endpoints.Clear();
            var revision = store.Read(owner).Revision;
            var saved = store.SaveCancellable(owner, revision, channels, key, clear, true, default, hide);
            if (revision != saved.Revision || force) jobs.NotifySaved(owner, saved.Revision, force);
            await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        await Save(new[] { a });
        check("First save loads one channel", calls.Count == 3 && jobs.Read(owner).TotalVideos == 2);
        var original = Tree();
        var video = original.Items.Values.First(node => node.Video != null);
        remote.SetPlayed(original, video, true, default);
        provider.Fail = true;
        var warm = await Restart(2);
        check("Restart offline restores the same item and played mark without provider calls", calls.Count == 0
            && warm.Items[video.Id].Video!.MediaSources.Single().Path == video.Video!.MediaSources.Single().Path
            && warm.Items[video.Id].Details == video.Details && warm.Items[video.Id].Brand == video.Brand
            && warm.Identity.ApiKey == null && remote.ReadPlayed(warm)![a].Contains(video.Id));
        await Restart(2, failRefresh: true);
        provider.Fail = false;
        await Save(new[] { a });
        check("Unchanged save keeps revision and publication", calls.Count == 0 && store.IsCurrent(original.Identity)
            && ReferenceEquals(Tree(), original));
        await Save(new[] { a, b });
        check("Only added channel fetched, old authorization expires and marks survive", calls.SequenceEqual(Enumerable.Repeat(b, 3))
            && !store.IsCurrent(original.Identity) && ReferenceEquals(Tree().Items[video.Id], video)
            && remote.ReadPlayed(Tree())![a].Contains(video.Id) && jobs.Read(owner).TotalVideos == 4);
        await Save(new[] { b, a }, "fixture-personal");
        check("Key change and reorder retain both channels without requests or published credentials",
            calls.Count == 0 && Tree().Identity.ApiKey == null && Tree().Items.Values.First().ChannelId == b);
        await Save(new[] { b, a }, hide: true);
        check("Hide Shorts refilters retained metadata", calls.Count == 0 && Tree().Videos[a].Count() == 1
            && jobs.Read(owner).TotalVideos == 2);
        await Save(new[] { b, a }, force: true);
        check("Explicit full refresh fetches both channels", calls.Count == 6 && jobs.Read(owner).TotalVideos == 2);
        await Save(new[] { b, a }, hide: false);
        check("Unhide restores cached Shorts even after filtered refresh", calls.Count == 0 && Tree().Videos[b].Count() == 2);
        await Save(new[] { b, a }, clear: true);
        check("Switching back to server key keeps videos", calls.Count == 0 && !store.Read(owner).HasApiKey
            && jobs.Read(owner).TotalVideos == 4);
        jobs.NotifyUpload(Tree(), new() { b });
        await jobs.DrainAsync();
        check("Upload still refreshes just one channel", calls.SequenceEqual(Enumerable.Repeat(b, 3)) && Tree().Videos[a].Count() == 2);
        await Save(new[] { b });
        check("Remove discards both views and played marks without fetching", calls.Count == 0
            && !Tree().Listings.ContainsKey(a) && !Tree().Items.ContainsKey(video.Id) && !remote.ReadPlayed(Tree())!.ContainsKey(a));
        check("Removed channel is deleted on disk", Files().Length == 1);
        provider.Fail = true;
        await Save(new[] { b, a });
        check("Failed addition leaves retained channel visible", calls.SequenceEqual(new[] { a })
            && jobs.Read(owner).State == "Failed" && Tree().Videos[b].Count() == 2);
        provider.Fail = false;
        await Restart(4);
        check("Restart after failed addition fetches only the missing channel", calls.SequenceEqual(Enumerable.Repeat(a, 3)));
        await Save(Array.Empty<string>());
        check("Last removal clears personal tree without requests", calls.Count == 0 && remote.For(owner) == null);
        provider.Fail = false;
        var channels = "abcdefghijklmnopqrstuvwxyz0".Select(c => "UC" + new string(c, 22)).ToArray();
        await Save(channels, "fixture-many", hide: true);
        check("Cold load of 27 channels fetches 27 single-page lists", calls.Count == 81 && jobs.Read(owner).TotalVideos == 27);
        var added = "UC" + new string('1', 22);
        await Save(channels.Append(added).ToArray());
        check("Adding channel 28 leaves all 27 cached channels alone", calls.SequenceEqual(Enumerable.Repeat(added, 3))
            && jobs.Read(owner).TotalVideos == 28);
        await Save(channels);
        check("Removing channel 28 does not refetch the 27 remaining lists", calls.Count == 0 && Tree().Listings.Count == 27);
        var prior = Tree();
        var restored = await Restart(27);
        check("All 27 filtered channels survive restart, including hidden Shorts", calls.Count == 0
            && restored.Items.Keys.SequenceEqual(prior.Items.Keys)
            && restored.Listings.Values.All(x => x.All.Length == 2 && x.Regular!.Length == 1));
        var file = Files().First();
        var bytes = File.ReadAllBytes(file);
        check("Listing files contain no plaintext titles or keys", !System.Text.Encoding.UTF8.GetString(bytes).Contains("regular001")
            && !System.Text.Encoding.UTF8.GetString(bytes).Contains("fixture-many"));
        bytes[^1] ^= 1;
        File.WriteAllBytes(file, bytes);
        await Restart(27);
        check("One damaged cache entry only refetches one channel", calls.Count == 3 && calls.Distinct().Count() == 1);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-8));
        await Restart(27);
        check("Expired entry is refreshed independently", calls.Count == 3 && calls.Distinct().Count() == 1);
        var other = Guid.NewGuid();
        store.SaveCancellable(other, 0, channels, "other", false, true, default, true);
        var otherDirectory = Path.Combine(directory, "listings", other.ToString("N"));
        Directory.CreateDirectory(otherDirectory);
        var otherSnapshot = store.Prepare(other);
        var otherFile = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{otherSnapshot.GenerationId:N}/{a}"))) + ".bin";
        File.Copy(file, Path.Combine(otherDirectory, otherFile));
        check("Copying a file across owners cannot expose a listing", remote.Restore(otherSnapshot, default) == null
            && remote.For(other) == null);
        store.RevokeAccount(other);
        check("Account removal clears its files", !Directory.Exists(otherDirectory));
        calls.Clear();
        jobs.NotifySaved(owner, prior.Identity.Revision - 1);
        await jobs.DrainAsync();
        check("Late save notification cannot replace a newer revision", calls.Count == 0 && ReferenceEquals(prior, Tree()));
        store.Delete(owner, prior.Identity.Revision);
        check("Profile removal clears listing files", !Directory.Exists(cachePath));
        jobs.Notify(owner);
        await jobs.DrainAsync();
        check("Deleting the profile discards all listings", remote.For(owner) == null && calls.Count == 0);
        await Save(new[] { a }, "fixture-fresh");
        check("Recreated profile cannot reuse prior listings", calls.Count == 3 && Tree().Identity.GenerationId != prior.Identity.GenerationId);
        var fetched = Tree().Listings[a].FetchedAt;
        options.MaxChannelVideos = 1;
        await Save(new[] { a }, hide: true);
        check("Smaller display limit reclassifies cached Shorts without fetching", calls.Count == 0
            && Tree().Videos[a].Count() == 1 && Tree().Listings[a].All.Length == 2);
        var reduced = await Restart(1);
        check("Filtering under a smaller limit preserves the original capacity and timestamp", calls.Count == 0
            && reduced.Listings[a].All.Length == 2 && reduced.Listings[a].FetchedAt == fetched);
        options.MaxChannelVideos = 2;
        await Save(new[] { a }, hide: false);
        check("Increasing back within the original capacity reuses both views", calls.Count == 0
            && Tree().Videos[a].Count() == 2 && Tree().Listings[a].Regular!.Length == 1);
        provider.ExtraPage = true;
        await Save(new[] { a }, hide: true, force: true);
        var twice = new[] { "channels", "playlistItems", "videos", "playlistItems", "videos" };
        check("Two pages share one channel lookup and retrieve both video batches", provider.Endpoints.SequenceEqual(twice));
        var expanded = await Restart(2);
        check("Regular videos from additional pages retain their own order after restart", calls.Count == 0
            && expanded.Listings[a].Regular!.Select(n => n.Name).SequenceEqual(new[] { "aregular001", "aregular002" })
            && expanded.Listings[a].All[1].Name.Contains("#Shorts"));
        options.MaxChannelVideos = 3;
        await Restart(2);
        check("Raising the channel limit refreshes undersized cache entries on disk", calls.Count == 5);
        await Save(new[] { a }, hide: false);
        check("Raising the channel limit refreshes undersized in-memory entries", provider.Endpoints.SequenceEqual(twice)
            && Tree().Videos[a].Count() == 3);
        options.ShowLikeCount = false;
        await Save(new[] { a }, hide: true);
        check("Like preference invalidates in-memory entries", provider.Endpoints.SequenceEqual(twice)
            && Tree().Listings[a].All.All(n => n.Details!.Stats == "32 views"));
        options.ShowCommentCount = true;
        var comments = await Restart(2);
        check("Comment preference invalidates disk entries", calls.Count == 5
            && comments.Listings[a].All.All(n => n.Details!.Stats == "32 views | 7 comments"));
        provider.OnDetails = () => options.ShowLikeCount = true;
        await Save(new[] { a }, hide: false);
        provider.OnDetails = null;
        check("Changing settings during a fetch does not mix formats across pages", provider.Endpoints.SequenceEqual(twice)
            && Tree().Listings[a].All.All(n => n.Details!.Stats == "32 views | 7 comments"));
        var updated = await Restart(3);
        check("Stored flags describe the format used during fetch", calls.Count == 5
            && updated.Listings[a].All.All(n => n.Details!.Stats == "32 views | 11 likes | 7 comments"));
        await Save(new[] { a }, hide: true);
        var beforeFailure = Tree();
        provider.RepeatToken = true;
        await Save(new[] { a }, force: true);
        check("Repeated page tokens stop retrieval without replacing the prior tree", provider.Endpoints.SequenceEqual(twice)
            && jobs.Read(owner).State == "Failed" && ReferenceEquals(beforeFailure, Tree()));
        provider.RepeatToken = false;

        // Suspend the real iterator between pages. A revision change must be
        // caught before the next request, even with a known uploads playlist.
        await Save(new[] { a }, clear: true);
        var charged = new List<string>();
        var metered = new PersonalYouTubeCatalog(store, client, (path, _) => charged.Add(path))
            { ServerApiKey = () => "fixture-server" };
        var snapshot = store.Prepare(owner);
        await foreach (var page in metered.ReadPagesAsync(snapshot, a, default))
            await metered.DetailsAsync(snapshot, page, default);
        check("Two successful pages charge only five requests", charged.SequenceEqual(twice.Select(path => "/" + path + "?"))
            && provider.Endpoints.SequenceEqual(twice));
        calls.Clear();
        charged.Clear();
        using var cancellation = new CancellationTokenSource();
        await using var cancelled = metered.ReadPagesAsync(snapshot, a, cancellation.Token).GetAsyncEnumerator();
        await cancelled.MoveNextAsync();
        cancellation.Cancel();
        var stopped = false;
        try { await cancelled.MoveNextAsync(); }
        catch (OperationCanceledException) { stopped = true; }
        check("Cancellation stops before any next-page request", stopped && charged.Count == 2 && calls.Count == 2);
        calls.Clear();
        charged.Clear();
        await using var pages = metered.ReadPagesAsync(snapshot, a, default).GetAsyncEnumerator();
        check("First page meters both actual calls", await pages.MoveNextAsync()
            && charged.SequenceEqual(new[] { "/channels?", "/playlistItems?" }));
        store.Delete(owner, snapshot.Revision);
        var rejected = false;
        try { await pages.MoveNextAsync(); }
        catch (InvalidOperationException) { rejected = true; }
        check("Revoked profile cannot read or charge a subsequent page", rejected && charged.Count == 2 && calls.Count == 2);
    }
}
