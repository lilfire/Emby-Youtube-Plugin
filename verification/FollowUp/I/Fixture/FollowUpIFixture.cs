using System.Net;
using System.Reflection;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace FollowUpIFixture;

// Isolated-server-only fixture for chapter I. It starts the production
// PersonalYouTubeJobRuntime with the plugin's live saved configuration and a
// controlled catalog transport. It never contacts googleapis.com.
public sealed class FixturePlugin : BasePlugin<BasePluginConfiguration>
{
    internal static string DataPath = "";
    public FixturePlugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) => DataPath = paths.DataPath;
    public override string Name => "Follow-up I Fixture";
    public override Guid Id => Guid.Parse("5b0f4a52-3c1e-4d7e-9a61-1f0c2b7d9e11");
}

[Route("/FollowUpI/Jobs", "POST,DELETE")]
[Authenticated(Roles = "Admin")]
public sealed class JobsRequest : IReturn<object> { }

[Route("/FollowUpI/Catalog", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class CatalogRequest : IReturn<object> { public bool Arm { get; set; } public bool Release { get; set; } public string? Description { get; set; } }

[Route("/FollowUpI/BlockPublication", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class BlockPublicationRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; public bool Remove { get; set; } }

[Route("/FollowUpI/Filler", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class FillerRequest : IReturn<object> { public long Bytes { get; set; } }

[Route("/FollowUpI/Overview", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class OverviewRequest : IReturn<object> { public long ItemId { get; set; } }

[Route("/FollowUpI/RemoveCreationPatch", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class RemoveCreationPatchRequest : IReturn<object> { }

[Route("/FollowUpI/LockMedia", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class LockMediaRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; public bool Release { get; set; } }

public sealed class FixtureService : IService
{
    private static readonly List<FileStream> Locks = new();
    private static IDisposable? _jobs;
    private static HttpClient? _http;
    private readonly ILibraryManager _library;
    private readonly IFileSystem _files;
    private readonly IUserManager _users;
    public FixtureService(ILibraryManager library, IFileSystem files, IUserManager users) { _library = library; _files = files; _users = users; }
    private static string Personal => Path.Combine(FixturePlugin.DataPath, "youtube-personal");
    private static Type Type(string name) => AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.YouTubePlugin")
        .GetType("Emby.YouTubePlugin." + name, true)!;
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public object Post(JobsRequest request)
    {
        lock (Catalog.Lock)
        {
            if (_jobs != null) throw new InvalidOperationException("Fixture jobs already started.");
            var jobsType = Type("PersonalYouTubeJobs");
            var current = jobsType.GetProperty("Current", Any)!;
            // A production runtime may exist when alpha was enabled at boot. Replace
            // it so no request can reach the real catalog transport in this fixture.
            var production = current.GetValue(null);
            var replaced = production != null;
            if (production is IDisposable disposable)
            {
                disposable.Dispose();
                ((Task)jobsType.GetMethod("DrainAsync", Any)!.Invoke(production, null)!).GetAwaiter().GetResult();
            }
            var plugin = Type("Plugin").GetProperty("Instance", Any)!.GetValue(null)!;
            var options = plugin.GetType().GetProperty("Options", Any)!.GetValue(plugin)!;
            _http = new HttpClient(new Catalog());
            _jobs = (IDisposable)Type("PersonalYouTubeJobRuntime").GetMethod("Start", Any)!
                .Invoke(null, new object?[] { Personal, _library, _files, options, _http, _users })!;
            return new { Started = true, ReplacedProductionRuntime = replaced, Configuration = "Plugin.Instance.Options (saved admin configuration)",
                Transport = "Controlled synthetic catalog; real yt-dlp/FFmpeg/Node media extraction" };
        }
    }
    public async Task<object> Delete(JobsRequest request)
    {
        IDisposable? jobs;
        lock (Catalog.Lock) { jobs = _jobs; _jobs = null; }
        if (jobs == null) return new { Stopped = true };
        Catalog.Hold?.TrySetResult(); Catalog.Hold = null;
        jobs.Dispose();
        await (Task)jobs.GetType().GetMethod("DrainAsync", Any)!.Invoke(jobs, null)!;
        _http?.Dispose(); _http = null;
        return new { Stopped = true };
    }
    public object Get(CatalogRequest request) => new { Calls = Catalog.Calls, Held = Catalog.Held, Armed = Catalog.Hold != null, Description = Catalog.Description, Errors = Catalog.Errors.ToArray() };
    public object Post(CatalogRequest request)
    {
        if (request.Description != null) Catalog.Description = request.Description;
        if (request.Arm) lock (Catalog.Lock) Catalog.Hold ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (request.Release) { Catalog.Hold?.TrySetResult(); Catalog.Hold = null; }
        return Get(new CatalogRequest());
    }
    public object Post(BlockPublicationRequest request)
    {
        // Plant a regular file where the native publisher must create the
        // generation media directory. Directory creation then fails honestly.
        var owner = _users.GetUserById(request.OwnerUserId) ?? throw new ArgumentException("Unknown owner.");
        if (owner.Policy.IsAdministrator || !owner.Name.StartsWith("followup-i-")) throw new ArgumentException("Synthetic owner only.");
        var store = Activator.CreateInstance(Type("PersonalYouTubeStore"), Any, null, new object[] { Personal }, null)!;
        var snapshot = store.GetType().GetMethod("Prepare", Any)!.Invoke(store, new object[] { owner.Id })!;
        Guid Value(string name) => (Guid)snapshot.GetType().GetProperty(name, Any)!.GetValue(snapshot)!;
        var path = Path.Combine(Personal, "media", owner.Id.ToString("N"), Value("CollectionId").ToString("N"), Value("GenerationId").ToString("N"));
        if (request.Remove) { if (File.Exists(path)) File.Delete(path); return new { Blocked = false, Removed = !File.Exists(path) }; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "followup-i publication blocker");
        return new { Blocked = File.Exists(path) };
    }
    public object Post(FillerRequest request)
    {
        // Synthetic bytes in the shared staging area count toward the shared budget.
        var directory = Path.Combine(Personal, "buffer", "followup-i-filler");
        var path = Path.Combine(directory, "filler.bin");
        if (request.Bytes <= 0) { if (Directory.Exists(directory)) Directory.Delete(directory, true); return new { Bytes = 0 }; }
        if (request.Bytes > 64L * 1024 * 1024) throw new ArgumentException("Filler too large.");
        Directory.CreateDirectory(directory);
        using (var file = new FileStream(path, FileMode.Create)) file.SetLength(request.Bytes);
        return new { Bytes = new FileInfo(path).Length };
    }
    public object Post(RemoveCreationPatchRequest request)
    {
        // Real Harmony unpatch of the production creation prefix (patch loss).
        // Only a server restart restores it; production then reports PatchLost.
        var hook = Type("PersonalYouTubeNativeCreationHook");
        var native = (MethodBase)hook.GetField("_native", Any)!.GetValue(null)!;
        var harmonyType = (Type)hook.GetField("_harmonyType", Any)!.GetValue(null)!;
        var owner = (string)hook.GetField("Owner", Any)!.GetValue(null)!;
        var harmony = Activator.CreateInstance(harmonyType, owner)!;
        var patchType = harmonyType.Assembly.GetType("HarmonyLib.HarmonyPatchType", true)!;
        harmonyType.GetMethods().Single(m => m.Name == "Unpatch" && m.GetParameters().Length == 3 && m.GetParameters()[1].ParameterType == patchType)
            .Invoke(harmony, new object[] { native, Enum.Parse(patchType, "All"), owner });
        var state = hook.GetMethod("Snapshot", Any)!.Invoke(null, null)!;
        return new { Installed = state.GetType().GetProperty("Installed")!.GetValue(state), Error = state.GetType().GetProperty("Error")!.GetValue(state) };
    }
    public object Post(LockMediaRequest request)
    {
        // Hold the owner's published media open without delete sharing, as an
        // antivirus scanner or backup reader would. Deletion then fails with I/O.
        lock (Locks)
        {
            if (request.Release) { foreach (var stream in Locks) stream.Dispose(); var released = Locks.Count; Locks.Clear(); return new { Released = released }; }
            var owner = _users.GetUserById(request.OwnerUserId) ?? throw new ArgumentException("Unknown owner.");
            if (owner.Policy.IsAdministrator || !owner.Name.StartsWith("followup-i-")) throw new ArgumentException("Synthetic owner only.");
            var root = Path.Combine(Personal, "media", owner.Id.ToString("N"));
            foreach (var file in Directory.EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories))
                Locks.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read));
            return new { Locked = Locks.Count };
        }
    }
    public object Get(OverviewRequest request)
    {
        var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Unknown item.");
        if (item.Path == null || !Path.GetFullPath(item.Path).StartsWith(Path.GetFullPath(Path.Combine(Personal, "media")) + Path.DirectorySeparatorChar))
            throw new ArgumentException("Personal synthetic item only.");
        return new { item.Name, item.Overview };
    }
}

internal sealed class Catalog : HttpMessageHandler
{
    internal static readonly object Lock = new();
    internal static int Calls;
    internal static TaskCompletionSource? Hold;
    internal static int Waiting;
    internal static bool Held => Hold != null && Waiting > 0;
    internal static readonly System.Collections.Concurrent.ConcurrentQueue<string> Errors = new();
    internal static string Description = "Follow-up I synthetic description";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "www.googleapis.com") throw new InvalidOperationException("Unexpected personal catalog host.");
        var args = uri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
        Interlocked.Increment(ref Calls);
        HttpResponseMessage Error(HttpStatusCode status, string reason) => new(status) {
            Content = new StringContent(JsonSerializer.Serialize(new { error = new { code = (int)status, message = "synthetic provider detail key=" + args["key"], errors = new[] { new { reason } } } }))
        };
        switch (args["key"])
        {
            case "followup-i-rejected": return Error(HttpStatusCode.BadRequest, "keyInvalid");
            case "followup-i-quota": return Error(HttpStatusCode.Forbidden, "quotaExceeded");
            case "followup-i-provider": return Error(HttpStatusCode.ServiceUnavailable, "backendError");
            case "followup-i-hold":
                // Holds only while armed; one release lets the job continue.
                var hold = Hold;
                if (hold != null)
                {
                    Interlocked.Increment(ref Waiting);
                    try { await hold.Task.WaitAsync(token).ConfigureAwait(false); }
                    finally { Interlocked.Decrement(ref Waiting); }
                }
                break;
            case "followup-i-ok": break;
            default: throw new InvalidOperationException("Unexpected synthetic key.");
        }
        object data;
        if (uri.AbsolutePath.EndsWith("/channels"))
            data = new { items = new[] { new { id = args["id"], contentDetails = new { relatedPlaylists = new { uploads = "UU" + args["id"][2..] } } } } };
        else if (uri.AbsolutePath.EndsWith("/playlistItems"))
            data = new { items = new[] { new { contentDetails = new { videoId = "DTi8wZ1a1TA" },
                snippet = new { channelId = "UC" + args["playlistId"][2..], title = "Follow-up I test video", description = Description } } } };
        else throw new InvalidOperationException("Unexpected personal catalog request.");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data)) };
    }
}
