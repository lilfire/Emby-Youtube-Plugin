using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpG/Uploads", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class GUploadRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string Scenario { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static readonly GGoogle Google = new();

    public async Task<object> Post(GUploadRequest request)
    {
        if (!OperatingSystem.IsLinux() || _paths.DataPath != "/config/data" ||
            File.ReadAllText("/config/data/followup-d-refresh.fixture") != "isolated-d-refresh\n")
            throw new InvalidOperationException("Owned fixture required.");
        var plugin = Production("Plugin").GetProperty("Instance", Any)!.GetValue(null)!;
        var options = Get(plugin, "Options")!;
        void Set(string name, object value) => options.GetType().GetProperty(name)!.SetValue(options, value);
        var entry = Production("PluginEntryPoint").GetField("_current", Any)!.GetValue(null)!;
        var invoker = Production("ChannelRefreshInvoker");
        var mgr = (IChannelManager)invoker.GetField("_channelMgr", Any)!.GetValue(null)!;
        if (request.Action == "Start")
        {
            ((Timer)entry.GetType().GetField("_pollTimer", Any)!.GetValue(entry)!).Change(-1, -1);
            foreach (var (type, field) in new[] { ("YouTubeApi", "Http"), ("YouTubeChannel", "ShortsHttp"),
                ("YouTubeChannel", "ShortsProbeHttp"), ("YouTubeUploadWatcher", "Client"), ("YouTubeImageProvider", "Http") })
                Connect(Production(type).GetField(field, Any)!.GetValue(null)!);
            Connect(RefreshCatalog!);
            Set("SavedItems", GGoogle.Channel('s') + ",PLgggggggggggggggggggggg");
            Set("ShowTrending", false);
            Set("ShowCategories", false);
            Set("WatchLaterPlaylist", "PLwwwwwwwwwwwwwwwwwwwwww");
            Set("ChannelSortBy", "date");
            Set("ShowShorts", true);
            Set("HideShorts", false);
            Set("TrendingRegion", "");
            Set("MaxChannelVideos", 50);
            Set("ApiKey", "fixture-shared");
        }
        if (request.Scenario.Length > 0)
        {
            Google.Calls.Clear();
            Google.Mode = request.Scenario;
        }
        if (request.Action is "Start" or "Cold" or "Scan" or "Recovered")
        {
            if (request.Action == "Recovered") Set("ApiKey", "fixture-reset");
            if (request.Action is "Start" or "Cold")
            {
                Production("YouTubeApi").GetMethod("InvalidateAllCache", Any)!.Invoke(null, null);
                // Simulate TTL expiry, retaining the stale disk fallback.
                foreach (var file in Directory.EnumerateFiles("/config/data/youtube-cache", "*.json"))
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
            }
            var registered = (IChannel)typeof(IChannelManager).GetMethod("GetChannel")!
                .MakeGenericMethod(Production("YouTubeChannel")).Invoke(mgr, null)!;
            await mgr.RefreshChannelContent(registered, 3, null, CancellationToken.None);
        }
        if (request.Action == "Automatic")
            await (Task)Call(entry, "PollWatchLaterPlaylists", Get(options, "ApiKey"),
                Get(options, "WatchLaterPlaylist"), CancellationToken.None)!;
        if (request.Action == "Poll")
        {
            var watcher = entry.GetType().GetField("_uploads", Any)!.GetValue(entry)!;
            await (Task)Call(watcher, "PollAsync", options, CancellationToken.None)!;
        }
        // Advance only the two-minute repair quiet window. Changes to Played
        // are made by Emby and the actual production folder synchronizer.
        invoker.GetField("_lastChannelScanTicks", Any)!.SetValue(null, 0L);
        return new { Calls = Google.Calls.ToArray() };
    }

    private static void Connect(object client) => typeof(HttpMessageInvoker)
        .GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(client, Google);
}

internal sealed class GGoogle : HttpMessageHandler
{
    internal string Mode = "initial";
    internal readonly ConcurrentQueue<string> Calls = new();
    internal static string Channel(char c) => "UC" + new string(c, 22);
    private static string Video(char c, int index) => $"Gupload{c}{index:000}";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var route = uri.Segments.Last();
        Task<HttpResponseMessage> Raw(string body, int status = 200) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8) });
        Task<HttpResponseMessage> Json(object body, int status = 200) => Raw(JsonSerializer.Serialize(body), status);
        if (route is "streams" or "shorts")
            return Raw("ytInitialData channelMetadataRenderer " + new string(' ', 900));
        if (route == "videos.xml")
        {
            if (query["key"] != null) throw new Exception("Feed credential!");
            var source = (query["channel_id"] ?? query["playlist_id"])![2];
            Calls.Enqueue("feed-" + source);
            var n = source switch { 's' when Mode is "shared" or "playlist" or "personal" or "private-fail" => 4,
                'g' when Mode is "playlist" or "personal" or "private-fail" => 4,
                'a' when Mode == "private-fail" => 3, 'a' when Mode == "personal" => 4, _ => 1 };
            return Raw("<feed xmlns='http://www.w3.org/2005/Atom' xmlns:yt='http://www.youtube.com/xml/schemas/2015'>" +
                $"<entry><yt:videoId>{Video(source,n)}</yt:videoId></entry></feed>");
        }
        if (uri.Host != "www.googleapis.com") return Raw("", 404);
        var id = (query["playlistId"] ?? query["id"])!;
        var c = route == "videos" ? id[7] : id[2];
        var later = query["pageToken"] != null;
        Calls.Enqueue(route + "-" + c + (later ? "-later" : ""));
        if (route == "channels") return Json(new { items = new[] { new { id, snippet = new { title = "Catalog " + c },
            contentDetails = new { relatedPlaylists = new { uploads = "UU" + id[2..] } } } } });
        if (route == "playlists") return Json(new { items = new[] { new { id, snippet = new { title = "List " + c }, contentDetails = new { itemCount = 2 } } } });
        if (route == "playlistItems")
        {
            if (c == 's' && Mode == "timeout") throw new TaskCanceledException("Simulated deadline");
            if (c == 's' && Mode == "quota") return Json(new { error = new { errors = new[] { new { reason = "quotaExceeded" } } } }, 403);
            if (later && ((c == 's' && Mode == "later") || (c == 'a' && Mode == "private-fail"))) return Raw("", 503);
            var n = c switch { 's' when Mode == "shared" => 4, 's' when Mode == "missed" => 5,
                's' when Mode is "later" or "recover" => 3, 'g' when Mode == "playlist" => 4,
                'a' when Mode == "personal" => 4, 'a' when Mode == "private-fail" => 3, _ => 1 };
            if (c == 'w' && Mode == "automatic") n = 6;
            return Json(new { nextPageToken = later ? null : "more", pageInfo = new { totalResults = 2 }, items = new[] { new {
                contentDetails = new { videoId = Video(c, later ? 2 : n) },
                snippet = new { channelId = Channel(c), title = Video(c, later ? 2 : n), channelTitle = "Catalog " + c,
                    description = "", publishedAt = "2026-09-01T10:00:00Z" } } } });
        }
        if (route == "videos") return Json(new { items = id.Split(',').Select(video => new { id = video,
            status = new { privacyStatus = "public", embeddable = true },
            contentDetails = new { duration = "PT15M13S" },
            snippet = new { channelId = Channel(c), title = video, channelTitle = "Catalog " + c,
                description = "Synthetic", publishedAt = "2026-09-01T10:00:00Z" } }) });
        throw new InvalidOperationException("Unexpected API route");
    }
}
