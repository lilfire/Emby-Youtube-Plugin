using Emby.YouTubePlugin;
using MediaBrowser.Controller.Channels;
using System.Globalization;
using System.Text.Json;

internal static class MappingChecks
{
    internal static async Task Run(string directory, Action<string, bool> check)
    {
        CheckPages(check);
        CheckMetadata(check);
        CheckChannels(check);
        await CheckDiskCache(directory, check);
        await CheckConcurrentReads(check).WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void CheckPages(Action<string, bool> check)
    {
        // The text guide uses a new cache key. Preserve all earlier aliases in order.
        var templates = new[] {
            "YouTubeConfiguration-settings8",
            "YouTubeConfiguration-settings7", "YouTubePersonalSettings-settings6",
            "YouTubeConfiguration-settings6", "YouTubeConfiguration-settings5",
            "YouTubeConfiguration-latest1", "YouTubeConfiguration-settings4",
            "YouTubePersonalSettings-settings5", "YouTubePersonalSettings-settings4",
            "YouTubeConfiguration-settings3", "YouTubeConfiguration-settings2",
            "YouTubePersonalSettings-settings3", "YouTubePersonalSettings-settings2",
            "YouTubeConfiguration-remote1", "YouTubePersonalSettings-remote1",
            "YouTubeConfiguration-alpha1", "YouTubePersonalSettings-alpha1",
            "YouTubeConfiguration", "YouTubePersonalSettings"
        };
        var pages = Plugin.ConfigurationPages().ToArray();
        var expected = templates.SelectMany(name => new[] {
            name, name.Contains('-') ? name.Replace("-", "js-") : name + "js"
        });
        check("New guide and 36 earlier page names resolve in order", pages.Select(p => p.Name).SequenceEqual(expected));
        check("Only current templates add menu links", pages.Where(p => p.EnableInMainMenu).Single() == pages[0]
            && pages.Where(p => p.EnableInUserMenu).Single() == pages[4]
            && new[] { pages[0], pages[4] }.All(p => p.MenuIcon == "ondemand_video" && p.DisplayName == "YouTube"));
        check("All page aliases resolve to embedded content", pages.Select((page, index) =>
        {
            var name = templates[index / 2].Split('-')[0];
            var expectedPath = "Emby.YouTubePlugin.Configuration." + name + (index % 2 == 0 ? ".html" : ".js");
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(expectedPath);
            return page.EmbeddedResourcePath == expectedPath && stream is { Length: > 0 };
        }).All(found => found));
        var assembly = typeof(Plugin).Assembly;
        using var html = new StreamReader(assembly.GetManifestResourceStream(pages[0].EmbeddedResourcePath)!);
        using var js = new StreamReader(assembly.GetManifestResourceStream(pages[1].EmbeddedResourcePath)!);
        var content = html.ReadToEnd();
        check("Text guide links to Google Cloud and uses the current controller",
            content.Contains("configurationpage?name=" + pages[1].Name + "\"")
            && content.Contains("https://console.cloud.google.com/apis/library/youtube.googleapis.com")
            && content.Contains("https://console.cloud.google.com/apis/credentials")
            && content.Contains("Back to settings") && content.Contains("Save key"));
        check("Setup no longer embeds or requests guide images",
            !content.Contains("data-guide-image") && !js.ReadToEnd().Contains("GuideImage")
            && !assembly.GetManifestResourceNames().Any(n => n.Contains(".Configuration.guide.")));
    }

    private static void CheckMetadata(Action<string, bool> check)
    {
        var video = JsonSerializer.SerializeToElement(new {
            id = "private1234",
            snippet = new {
                title = "Test", description = "Description", channelTitle = "Author",
                channelId = "UC" + new string('v', 22), defaultAudioLanguage = "no", defaultLanguage = "en",
                publishedAt = "2025-12-31T23:30:00-02:00"
            },
            statistics = new { viewCount = "12345", likeCount = 0, commentCount = "67" },
            contentDetails = new { duration = "PT12M", regionRestriction = new {
                allowed = new[] { "NO", "SE" }, blocked = new[] { "se" } } }
        });
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("nb-NO");
            foreach (var (likes, comments, line) in new[] {
                (false, false, "12,345 views"), (true, false, "12,345 views | 0 likes"),
                (false, true, "12,345 views | 67 comments"), (true, true, "12,345 views | 0 likes | 67 comments") })
            {
                var result = VideoMetadataReader.Read(video, (likes, comments));
                check($"Metadata shows likes={likes}, comments={comments} consistently", result.Details.Stats == line
                    && result.Overview == line + "\n\nDescription" && result.Details.Author == "Author"
                    && result.Details.Language == "no" && result.Premiere == new DateTime(2026, 1, 1, 1, 30, 0, DateTimeKind.Utc));
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }

        var invalid = JsonSerializer.SerializeToElement(new {
            snippet = new { description = "  " },
            statistics = new { viewCount = "-1", likeCount = "hidden", commentCount = "9223372036854775808" }
        });
        var omitted = VideoMetadataReader.Read(invalid, (true, true));
        check("Missing, negative, malformed and overflowing counts are omitted",
            omitted.Overview == null && omitted.Details.Stats == "" && omitted.Premiere == null);
        check("Description alone has no blank prefix", VideoMetadataReader.Read(
            JsonSerializer.SerializeToElement(new { snippet = new { description = "Only" } }), default).Overview == "Only");
        check("Statistics alone have no blank suffix", VideoMetadataReader.Read(
            JsonSerializer.SerializeToElement(new { statistics = new { viewCount = 0 } }), default).Overview == "0 views");
        check("Region filter is optional and respects both country lists",
            !VideoMetadataReader.BlockedInRegion(video, "") && !VideoMetadataReader.BlockedInRegion(video, "no")
            && VideoMetadataReader.BlockedInRegion(video, "SE") && VideoMetadataReader.BlockedInRegion(video, "US"));
        var empty = JsonSerializer.SerializeToElement(new { contentDetails = new {
            regionRestriction = new { allowed = Array.Empty<string>() } } });
        check("An empty allowed list blocks a selected region", VideoMetadataReader.BlockedInRegion(empty, "NO"));

        using var doc = JsonSerializer.SerializeToDocument(new { items = new[] { video } });
        var details = new Dictionary<string, YouTubeVideoDetails>();
        var item = YouTubeChannel.MapPersonalVideos(doc, new() { "private1234" }, details).Single();
        check("Personal mapping returns metadata without populating shared details",
            item.Overview == "12,345 views\n\nDescription" && details["private1234"].Stats == "12,345 views"
            && YouTubeChannel.SharedDetails(item.Id) == null);
    }

    private static void CheckChannels(Action<string, bool> check)
    {
        var id = "UC" + new string('h', 22);
        using var doc = JsonSerializer.SerializeToDocument(new { items = new[] { new {
            id, snippet = new { title = "Example", thumbnails = new {
                high = new { url = "https://i.ytimg.com/high" }, medium = new { url = "https://i.ytimg.com/medium" }
            } },
            contentDetails = new { relatedPlaylists = new { uploads = "UU" + id[2..] } }
        } } });
        var byHandle = YouTubeApi.ReadChannelDetails(doc, null);
        check("Handle resolution returns the channel, uploads playlist and best thumbnail",
            byHandle == (id, "Example", "https://i.ytimg.com/high", "UU" + id[2..])
            && YouTubeChannel.SharedBrand(id)?.Name == "Example");
        check("ID lookup retains its original identifier", YouTubeApi.ReadChannelDetails(doc, "requested").id == "requested");
        using var missing = JsonDocument.Parse("{\"items\":[]}");
        check("Only ID lookup can preserve its ID on missing results",
            YouTubeApi.ReadChannelDetails(missing, null) == default && YouTubeApi.ReadChannelDetails(null, null) == default
            && YouTubeApi.ReadChannelDetails(missing, id) == (id, null, null, null)
            && YouTubeApi.ReadChannelDetails(null, id) == (id, null, null, null));
    }

    private static JsonDocument Response(int value) => JsonSerializer.SerializeToDocument(new { items = new[] { value } });
    private static int Value(JsonDocument? doc) => doc!.RootElement.GetProperty("items")[0].GetInt32();

    private static async Task CheckDiskCache(string directory, Action<string, bool> check)
    {
        Directory.CreateDirectory(directory);
        var calls = 0;
        var offline = false;
        var cache = new YouTubeResponseCache(() => directory, (_, _) =>
        {
            calls++;
            return Task.FromResult(offline ? null : Response(calls));
        });
        const string key = "test-channel-a";
        var tag = YouTubeResponseCache.GetPlaylistCacheTag(" PL-a ");
        Task<JsonDocument?> Read() => cache.ReadAsync(key, default, 60_000, tag);
        using var first = await Read();
        using var memory = await Read();
        check("Memory cache returns independently disposable documents",
            calls == 1 && !ReferenceEquals(first, memory) && Value(first) == Value(memory));
        var path = Directory.GetFiles(directory, "*.json").Single();
        check("Disk cache uses opaque names and leaves no temporary files",
            !Path.GetFileName(path).Contains(key) && !Directory.EnumerateFiles(directory, "*.tmp").Any());
        cache.InvalidateAllCache();
        using var promoted = await Read();
        check("Clearing memory retains eligible disk entries", calls == 1 && Value(promoted) == 1);

        File.WriteAllText(path, "{\"items\":false}");
        cache.InvalidateAllCache();
        using var repaired = await Read();
        check("A malformed disk payload is replaced by a fresh response", calls == 2 && Value(repaired) == 2);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
        cache.InvalidateAllCache();
        offline = true;
        using var preview = await Read();
        check("A stale entry is usable for a preview during an outage", calls == 3 && Value(preview) == 2);
        var rejected = false;
        try
        {
            await YouTubeWatchStateScan.RunAsync(null, async () =>
            {
                using var duringScan = await Read();
                check("Scan does not consume the stale preview", duringScan == null && calls == 4);
                return new ChannelItemResult { Items = new List<ChannelItemInfo>() };
            });
        }
        catch (InvalidDataException) { rejected = true; }
        check("Failed scans reject partial listings", rejected);

        offline = false;
        var otherTag = YouTubeResponseCache.GetPlaylistCacheTag("PL-b");
        using var other = await cache.ReadAsync("other", default, 60_000, otherTag);
        cache.InvalidateCacheContaining("PL-a");
        cache.InvalidateAllCache();
        using var retained = await cache.ReadAsync("other", default, 60_000, otherTag);
        check("Playlist tag invalidation removes only the matching disk entry",
            calls == 5 && Value(retained) == Value(other) && !File.Exists(path));
        using var fresh = await Read();
        check("Invalidated playlist is fetched again", calls == 6 && Value(fresh) == 6);
    }

    private static async Task CheckConcurrentReads(Action<string, bool> check)
    {
        var calls = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken = default;
        var cache = new YouTubeResponseCache(() => null, async (_, token) =>
        {
            requestToken = token;
            var request = ++calls;
            await release.Task.WaitAsync(token);
            return Response(request);
        });
        Task<JsonDocument?> Read(CancellationToken token = default) => cache.ReadAsync("same", token, 60_000);
        static async Task<bool> Cancelled(Task<JsonDocument?> pending)
        {
            try { using var unexpected = await pending; return false; }
            catch (OperationCanceledException) { return true; }
        }
        using var cancellation = new CancellationTokenSource();
        var first = Read(cancellation.Token);
        var other = Read();
        cancellation.Cancel();
        check("Cancelling one coalesced waiter keeps its peer alive",
            await Cancelled(first) && calls == 1 && !requestToken.IsCancellationRequested);
        cache.InvalidateAllCache();
        var releaseOld = release;
        release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterInvalidation = Read();
        check("A new cache generation cannot join an old request", calls == 2);
        release.SetResult();
        using var current = await afterInvalidation;
        releaseOld.SetResult();
        using var old = await other;
        using var hit = await Read();
        check("A late old response cannot overwrite the new cache generation",
            Value(old) == 1 && Value(current) == 2 && Value(hit) == 2 && calls == 2);

        release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        cache.InvalidateAllCache();
        using var last = new CancellationTokenSource();
        var waiting = Read(last.Token);
        last.Cancel();
        check("The final departing waiter cancels the transport",
            await Cancelled(waiting) && requestToken.IsCancellationRequested);
        release.SetResult();
        using var replacement = await Read();
        check("A cancelled request can be retried", calls == 4 && Value(replacement) == 4);
    }
}
