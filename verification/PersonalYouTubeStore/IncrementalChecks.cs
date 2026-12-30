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
        internal bool Fail;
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
            var ids = new[] { letter + "regular001", letter + "short00001" };
            object body = endpoint switch {
                "channels" when Fail => new { items = Array.Empty<object>() },
                "channels" => new { items = new[] { new { id = channel, snippet = new { title = "Channel " + letter },
                    contentDetails = new { relatedPlaylists = new { uploads = "UU" + channel[2..] } } } } },
                "playlistItems" => new { items = ids.Select(id => new { contentDetails = new { videoId = id },
                    snippet = new { channelId = channel, title = id, description = "" } }) },
                _ => new { items = ids.Select(id => new { id, status = new { privacyStatus = "public" },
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
        var remote = new PersonalYouTubeRemote(store, catalog, new(), DispatchProxy.Create<IUserManager, Users>());
        using var jobs = new PersonalYouTubeJobs(directory, (_, _, _) => throw new InvalidOperationException())
            { Remote = remote, Catalog = catalog };
        PersonalYouTubeRemote.Tree Tree() => remote.For(owner)!;
        var calls = provider.Calls;
        async Task Save(string[] channels, string? key = null, bool? hide = null, bool force = false, bool clear = false)
        {
            calls.Clear();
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
        provider.Fail = true;
        await Save(new[] { b, a });
        check("Failed addition leaves retained channel visible", calls.SequenceEqual(new[] { a })
            && jobs.Read(owner).State == "Failed" && Tree().Videos[b].Count() == 2);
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
        jobs.NotifySaved(owner, prior.Identity.Revision - 1);
        await jobs.DrainAsync();
        check("Late save notification cannot replace a newer revision", calls.Count == 0 && ReferenceEquals(prior, Tree()));
        store.Delete(owner, prior.Identity.Revision);
        jobs.Notify(owner);
        await jobs.DrainAsync();
        check("Deleting the profile discards all listings", remote.For(owner) == null && calls.Count == 0);
        await Save(new[] { a }, "fixture-fresh");
        check("Recreated profile cannot reuse prior listings", calls.Count == 3 && Tree().Identity.GenerationId != prior.Identity.GenerationId);
    }
}
