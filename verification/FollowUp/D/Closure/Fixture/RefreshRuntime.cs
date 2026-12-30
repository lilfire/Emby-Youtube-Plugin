using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/RefreshRuntime", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DRefreshRuntimeRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string OwnerUserId { get; set; } = "";
    public string Downloader { get; set; } = "";
    public string Ffmpeg { get; set; } = "";
    public string Node { get; set; } = "";
    public bool Rearm { get; set; }
    public bool SyntheticServerKey { get; set; }
    public bool IncludeExtraVideo { get; set; }
    public long ItemId { get; set; }
}

public sealed partial class FixtureService
{
    private static object? RefreshJobs;
    private static HttpClient? RefreshCatalog;
    public object Get(DRefreshRuntimeRequest request) => DRefreshBoundary.Snapshot();
    public async Task<object> Post(DRefreshRuntimeRequest request)
    {
        // This fixture must never take over a normally configured server runtime.
        var ownedWindows = OperatingSystem.IsWindows() && Path.GetFullPath(_paths.DataPath).Contains(
            "Closure" + Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows() && !ownedWindows)
        {
            var data = Path.GetFullPath(_paths.DataPath);
            var fixture = Path.GetDirectoryName(Path.GetDirectoryName(data)!);
            var storage = Path.GetFullPath("D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019");
            var marker = Path.Combine(data, "followup-d-refresh.fixture");
            ownedWindows = fixture != null && string.Equals(Path.GetDirectoryName(fixture), storage, StringComparison.OrdinalIgnoreCase)
                && System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(fixture), "\\Ad-closure-refresh-20261027-[a-z0-9-]+\\z")
                && string.Equals(data, Path.Combine(fixture, "data", "data"), StringComparison.OrdinalIgnoreCase)
                && File.Exists(marker) && File.ReadAllText(marker) == "isolated-d-refresh\n";
        }
        var ownedLinux = OperatingSystem.IsLinux() && Path.GetFullPath(_paths.DataPath) == "/config/data"
            && File.Exists("/config/data/followup-d-refresh.fixture")
            && File.ReadAllText("/config/data/followup-d-refresh.fixture") == "isolated-d-refresh\n";
        if (!ownedWindows && !ownedLinux) throw new InvalidOperationException("Owned D fixture required.");
        if (request.Action == "Inspect")
        {
            var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Published source required.");
            var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", item.InternalId)
                ?? throw new ArgumentException("Published proof required.");
            var owner = _users.GetUserById((Guid)Get(proof, "Owner")!);
            if (owner?.Name is not ("native-privacy-fixture-a" or "native-privacy-fixture-b") || owner.Policy.IsAdministrator)
                throw new ArgumentException("Synthetic owner only.");
            using var input = File.OpenRead(item.Path);
            return new { Owner = Get(proof, "Owner"), Generation = Get(proof, "Generation"),
                SHA256 = Get(proof, "Sha256"), ActualSHA256 = Convert.ToHexString(SHA256.Create().ComputeHash(input)),
                Bytes = input.Length, SourceId = item.InternalId };
        }
        if (request.Action == "StartRemote" || ownedLinux && request.Action == "StartRemoteTv")
        {
            if (RefreshJobs != null || Production("PersonalYouTubeJobs").GetProperty("Current", Any)!.GetValue(null) != null)
                throw new InvalidOperationException("Existing runtime must be preserved.");
            var configuration = Create(Production("PluginConfiguration"));
            void Set(string name, object value) => configuration.GetType().GetProperty(name)!.SetValue(configuration, value);
            Set("PersonalYouTubeAlphaEnabled", true);
            if (request.SyntheticServerKey) Set("ApiKey", "fixture-server-key");
            Set("MaxChannelVideos", request.IncludeExtraVideo ? 51 : 50);
            Set("PersonalYouTubeMaxVideos", 2);
            if (request.Action == "StartRemoteTv")
            {
                Set("PersonalYouTubeTvHls", true);
                Set("PersonalYouTubeDownloaderPath", "/config/personal-tools/mock-resolver");
                Set("PersonalYouTubeNodePath", "/config/personal-tools/node");
            }
            RefreshCatalog = new HttpClient(new DRefreshCatalog { Remote = true, Tv = request.Action == "StartRemoteTv" });
            RefreshJobs = Production("PersonalYouTubeJobRuntime").GetMethod("Start", Any)!
                .Invoke(null, new object?[] { Personal, _library, configuration, _users, RefreshCatalog });
        }
        else if (request.Action == "Start")
        {
            if (RefreshJobs != null || Production("PersonalYouTubeJobs").GetProperty("Current", Any)!.GetValue(null) != null)
                throw new InvalidOperationException("Existing runtime must be preserved.");
            foreach (var path in new[] { request.Downloader, request.Ffmpeg, request.Node })
                if (!Path.IsPathRooted(path) || !File.Exists(path)) throw new ArgumentException("Absolute installed tools required.");
            // Emby loads plugins in its own load context. Keep fixture method
            // metadata free of production type references (native event type
            // discovery reflects every loaded assembly before this route runs).
            var configuration = Create(Production("PluginConfiguration"));
            void Set(string name, object value) => configuration.GetType().GetProperty(name)!.SetValue(configuration, value);
            Set("PersonalYouTubeAlphaEnabled", true);
            if (request.SyntheticServerKey) Set("ApiKey", "fixture-server-key");
            Set("PersonalYouTubeDownloaderPath", request.Downloader);
            Set("PersonalYouTubeFfmpegPath", request.Ffmpeg);
            Set("PersonalYouTubeNodePath", request.Node);
            Set("PersonalYouTubeMaxVideos", 1);
            Set("PersonalYouTubeMaxVideoBytes", 64L * 1024 * 1024);
            Set("PersonalYouTubeMaxCollectionBytes", 128L * 1024 * 1024);
            Set("PersonalYouTubeMaxStorageBytes", 512L * 1024 * 1024);
            var media = Path.Combine(_paths.DataPath, "D5Fixture01.mp4");
            if (!File.Exists(media) || new FileInfo(media).LinkTarget != null) throw new InvalidOperationException("Expected generated D media.");
            DRefreshBoundary.Install(Production("PersonalYouTubeNativePublisher"), Production("PersonalYouTubeVideoBuffer"),
                Production("PersonalYouTubeInitialRefresh"), media);
            RefreshCatalog = new HttpClient(new DRefreshCatalog());
            try { RefreshJobs = Production("PersonalYouTubeJobRuntime").GetMethod("StartLocalFixture", Any)!
                .Invoke(null, new object?[] { Personal, _library, _files, configuration, RefreshCatalog, _users }); }
            catch { RefreshCatalog.Dispose(); RefreshCatalog = null; throw; }
        }
        else if (request.Action == "Stop")
        {
            DRefreshBoundary.Release(false);
            if (RefreshJobs != null)
            {
                ((IDisposable)RefreshJobs).Dispose();
                await ((Task)Call(RefreshJobs, "DrainAsync")!).ConfigureAwait(false);
                RefreshJobs = null;
            }
            RefreshCatalog?.Dispose(); RefreshCatalog = null;
        }
        else if (request.Action == "Arm")
        {
            var owner = _users.GetUserById(request.OwnerUserId);
            if (RefreshJobs == null || owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator)
                throw new ArgumentException("Running synthetic A only.");
            DRefreshBoundary.Arm(owner.Id);
        }
        else if (request.Action == "Release") DRefreshBoundary.Release(request.Rearm);
        else throw new ArgumentException("Unknown fixture action.");
        return new { Running = RefreshJobs != null, Boundary = DRefreshBoundary.Snapshot() };
    }
}

// The catalog and fixed input URL are controlled. Runtime, profile API,
// scheduler, yt-dlp process, VideoBuffer and native publication are production.
internal sealed partial class DRefreshCatalog : HttpMessageHandler
{
    internal bool Remote { get; init; }
    internal bool Tv { get; init; }
    static partial void BeforeResponse(string channel, CancellationToken cancellationToken);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        if (Tv && uri.Host == "fixture.googlevideo.com" && uri.AbsolutePath == "/videoplayback")
        {
            var name = uri.Query switch { "?video" => "v", "?audio" => "a", _ => throw new InvalidOperationException() };
            var data = File.ReadAllBytes("/config/personal-tools/" + name + ".mp4");
            var range = request.Headers.Range!.Ranges.Single();
            var start = (int)range.From!.Value;
            var end = (int)Math.Min(data.Length - 1, range.To!.Value);
            var bytes = new ByteArrayContent(data, start, end - start + 1);
            bytes.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(start, end, data.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = bytes });
        }
        if (Remote && ((uri.Host == "i.ytimg.com" && uri.AbsolutePath.StartsWith("/vi/PRemote", StringComparison.Ordinal))
            || (uri.Host == "yt3.ggpht.com" && uri.AbsolutePath == "/fixture-channel")))
        {
            var pixel = new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            pixel.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = pixel });
        }
        if (uri.Host != "www.googleapis.com" || request.Method != HttpMethod.Get) throw new InvalidOperationException("Unexpected catalog operation.");
        var query = uri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
        string channel;
        object body;
        if (uri.AbsolutePath == "/youtube/v3/channels")
        {
            channel = query["id"];
            body = new { items = new[] { new { id = channel, snippet = new { title = "Catalog " + channel[2],
                thumbnails = new { high = new { url = "https://yt3.ggpht.com/fixture-channel" } } },
                contentDetails = new { relatedPlaylists = new { uploads = "UU" + channel[2..] } } } } };
        }
        else if (uri.AbsolutePath == "/youtube/v3/playlistItems")
        {
            channel = "UC" + query["playlistId"][2..];
            if (Remote)
            {
                var offset = query.ContainsKey("pageToken") ? 50 : 0;
                body = new { nextPageToken = offset == 0 ? "second" : null,
                    items = Enumerable.Range(offset,50).Select(i => new { contentDetails = new { videoId = "PRemote" + channel[2] + i.ToString("D3") },
                        snippet = new { channelId = channel, title = "fixture", description = "" } }) };
            }
            else body = new { items = new[] { new { contentDetails = new { videoId = "D5Fixture01" },
                snippet = new { channelId = channel, title = "D actual downloader fixture", description = "Locally generated silent test pattern." } } } };
        }
        else if (Remote && uri.AbsolutePath == "/youtube/v3/videos")
        {
            channel = "UC" + new string(query["id"][7], 22);
            body = new { items = query["id"].Split(',').Select(id => new { id,
                status = new { privacyStatus = id.EndsWith("000") ? "private" : "public", embeddable = !id.EndsWith("001") },
                contentDetails = new { duration = "PT53M13S" },
                snippet = new { channelId = channel, title = "Remote " + id, channelTitle = "Catalog " + channel[2],
                    description = "Metadata only", publishedAt = "2026-09-01T10:00:00Z" } }) };
        }
        else throw new InvalidOperationException("Unexpected catalog route.");
        if (uri.AbsolutePath.EndsWith("/playlistItems", StringComparison.Ordinal)) BeforeResponse(channel, cancellationToken);
        DRefreshBoundary.Catalog(channel, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query["key"]))));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
    }
}

// Timing-only prefix, before the publisher takes its owner lease. The actual
// preparing root already exists, and the buffers came from VideoBuffer.
internal static class DRefreshBoundary
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly object Gate = new();
    private static readonly ManualResetEventSlim Signal = new(false);
    private static readonly List<object> Publications = new(), CatalogCalls = new(), Failures = new();
    private static Guid Owner;
    private static bool Installed, Armed, Active, Reached, TimedOut, Rearm;
    private static string? LocalInput;
    private static int LocalCalls;
    internal static void Install(Type publisher, Type buffer, Type refresh, string media)
    {
        lock (Gate)
        {
            if (Installed)
            {
                if (LocalInput != new Uri(media).AbsoluteUri) throw new InvalidOperationException("Different D media.");
                return;
            }
            LocalInput = new Uri(media).AbsoluteUri;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "0Harmony");
            var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
            var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
            var harmony = Activator.CreateInstance(harmonyType, "followup-d.refresh-timing")!;
            harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
                .Invoke(harmony, new object?[] { publisher.GetMethod("PublishInitialVideosAsync", Any),
                    Activator.CreateInstance(methodType, typeof(DRefreshBoundary).GetMethod(nameof(BeforePublish), Any)!), null, null, null });
            harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
                .Invoke(harmony, new object?[] { buffer.GetMethod("DownloadCommand", Any), null,
                    Activator.CreateInstance(methodType, typeof(DRefreshBoundary).GetMethod(nameof(SelectInput), Any)!), null, null });
            foreach (var method in new[] { buffer.GetMethod("DownloadAsync", Any), refresh.GetMethod("RunPreparedAsync", Any) })
                harmonyType.GetMethods().Single(value => value.Name == "Patch" && value.GetParameters().Length == 5)
                    .Invoke(harmony, new object?[] { method, null,
                        Activator.CreateInstance(methodType, typeof(DRefreshBoundary).GetMethod(nameof(ObserveTask), Any)!), null, null });
            Installed = true;
        }
    }
    // Only this isolated service changes the last, known catalog URL. Keep
    // the real downloader, format selection, output path and all byte limits.
    private static void SelectInput(ProcessStartInfo __result)
    {
        var args = __result.ArgumentList;
        if (LocalInput == null || args[^1] != "https://www.youtube.com/watch?v=D5Fixture01"
            || !new Uri(LocalInput).IsFile || !args.Contains("--ignore-config"))
            throw new InvalidOperationException("Unexpected D download command.");
        args[^1] = "--enable-file-urls";
        args.Add(LocalInput);
        Interlocked.Increment(ref LocalCalls);
    }
    private static void ObserveTask(MethodBase __originalMethod, Task __result)
    {
        // Observe the original task; never replace its result or exception.
        _ = __result.ContinueWith(task => {
            if (task.Exception == null) return;
            var error = task.Exception.GetBaseException();
            var frames = new System.Diagnostics.StackTrace(error).GetFrames()?.Select(frame => frame.GetMethod())
                .Where(method => method != null).Select(method => method!.DeclaringType?.FullName + "." + method.Name).ToArray();
            lock (Gate) Failures.Add(new { Operation = __originalMethod.Name, Type = error.GetType().Name,
                // Only fixed production messages are safe; URLs/provider text stay private.
                Message = error.Message.StartsWith("Personal YouTube ", StringComparison.Ordinal) ? error.Message : "[withheld]", Frames = frames });
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private static object Value(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static void BeforePublish(object __0, object __1, Array __2)
    {
        var buffers = __2.Cast<object>().Select(video => {
            using var input = File.OpenRead((string)Value(video, "Path"));
            return new { Owner = Value(video, "OwnerUserId"), Generation = Value(video, "GenerationId"),
                Revision = Value(video, "Revision"), VideoId = Value(video, "VideoId"), Bytes = Value(video, "Bytes"),
                SHA256 = Value(video, "SHA256"), ActualSHA256 = Convert.ToHexString(SHA256.Create().ComputeHash(input)) };
        }).ToArray();
        lock (Gate)
        {
            Publications.Add(new { Owner = Value(__0, "OwnerUserId"), Generation = Value(__0, "GenerationId"),
                Revision = Value(__0, "Revision"), KeyRevision = Value(__0, "KeyRevision"),
                RootId = Value(Value(__1, "Root"), "InternalId"), RootGuid = Value(Value(__1, "Root"), "ItemId"), Buffers = buffers });
            if (!Armed || Active || (Guid)Value(__0, "OwnerUserId") != Owner) return;
            Active = Reached = true;
        }
        var released = Signal.Wait(TimeSpan.FromSeconds(25));
        lock (Gate) { TimedOut = !released; Active = false; Armed = released && Rearm; Rearm = false; if (Armed) { Reached = false; Signal.Reset(); } }
    }
    internal static void Catalog(string channel, string keyDigest) { lock (Gate) CatalogCalls.Add(new { Channel = channel, KeySHA256 = keyDigest }); }
    internal static void Arm(Guid owner) { lock (Gate) { if (Active || Armed) throw new InvalidOperationException("Boundary active."); Owner = owner; Armed = true; Reached = TimedOut = Rearm = false; Signal.Reset(); } }
    internal static void Release(bool rearm) { lock (Gate) { Rearm = rearm; if (!Active) Armed = false; Signal.Set(); } }
    internal static object Snapshot() { lock (Gate) return new { Installed, Armed, Active, Reached, TimedOut, LocalCalls, Publications = Publications.ToArray(), CatalogCalls = CatalogCalls.ToArray(), Failures = Failures.ToArray() }; }
}
