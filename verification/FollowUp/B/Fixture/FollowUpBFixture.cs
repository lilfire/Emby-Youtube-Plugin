using System.Collections.Concurrent;
using System.Reflection;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

// Isolated-server-only test adapter for chapter B: reads native Sync state
// directly (bypassing HTTP), triggers native library-change notifications on
// synthetic fixture items and records messages a non-WebSocket session
// controller would receive. Production code is not altered.
public sealed class FixturePlugin : BasePlugin<BasePluginConfiguration>
{
    public FixturePlugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) { SoftwareFixture.Install(paths); }
    public override string Name => "Follow-up B Fixture";
    public override Guid Id => Guid.Parse("4b1f6a2e-7c3d-4e8a-9b05-1c2d3e4f5a6b");
}

[Route("/FollowUpB/SyncJobs", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class SyncJobsRequest : IReturn<object> { }

[Route("/FollowUpB/NativeLibraries", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class NativeLibrariesRequest : IReturn<object> { }

[Route("/FollowUpB/NativeCacheItems", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class NativeCacheItemsRequest : IReturn<object> { public long LibraryId { get; set; } }

[Route("/FollowUpB/ForwardTimer", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class ForwardTimerRequest : IReturn<object>
{
    public long ItemId { get; set; }
    public string Stamp { get; set; } = "";
}

[Route("/FollowUpB/Gate", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class GateRequest : IReturn<object> { }

[Route("/FollowUpB/Events", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class EventsRequest : IReturn<object> { }

[Route("/FollowUpB/Sessions", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class SessionsRequest : IReturn<object> { }

[Route("/FollowUpB/Global", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class GlobalRequest : IReturn<object> { }

[Route("/FollowUpB/GlobalControl", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class GlobalControlRequest : IReturn<object> { public long ItemId { get; set; } public string Stamp { get; set; } = ""; public bool ActivityOnly { get; set; } public bool GenerationOnly { get; set; } public bool Historical { get; set; } }

[Route("/FollowUpB/NotificationRecorder", "GET,POST,DELETE")]
[Authenticated(Roles = "Admin")]
public sealed class NotificationRecorderRequest : IReturn<object> { }

public class NotificationRecorder : DispatchProxy
{
    internal readonly ConcurrentQueue<string> Titles = new();
    internal readonly ConcurrentQueue<string> Items = new();
    internal Array? Configuration;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "get_Name") return "B isolated notification recorder";
        if (method?.Name == "SendNotification")
        {
            var request = args![0]!;
            Titles.Enqueue((string?)request.GetType().GetProperty("Title")!.GetValue(request) ?? "");
            if (request.GetType().GetProperty("Item")!.GetValue(request) is MediaBrowser.Model.Dto.BaseItemDto item) Items.Enqueue(item.Id);
            return Task.CompletedTask;
        }
        if (method?.Name == "GetConfiguredNotifications") return Configuration ?? Array.CreateInstance(method.ReturnType.GetElementType()!, 0);
        throw new NotSupportedException();
    }
}

[Route("/FollowUpB/EmitJob", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EmitJobRequest : IReturn<object> { public long JobId { get; set; } public string DeviceId { get; set; } = ""; public string Stamp { get; set; } = ""; }

[Route("/FollowUpB/AdminControl", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class AdminControlRequest : IReturn<object> { public string Stamp { get; set; } = ""; }

[Route("/FollowUpB/Emit", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EmitRequest : IReturn<object>
{
    public string[] UserIds { get; set; } = Array.Empty<string>();
    public long[] ItemIds { get; set; } = Array.Empty<long>();
    public string Stamp { get; set; } = "";
    public bool Typed { get; set; }
    public bool Factory { get; set; }
    public bool NoRecipients { get; set; }
    public bool Public { get; set; }
}

[Route("/FollowUpB/Sweep", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class SweepRequest : IReturn<object> { }

[Route("/FollowUpB/TouchItems", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class TouchItemsRequest : IReturn<object> { public long[] ItemIds { get; set; } = Array.Empty<long>(); }

[Route("/FollowUpB/Recorder", "GET,POST,DELETE")]
[Authenticated(Roles = "Admin")]
public sealed class RecorderRequest : IReturn<object> { public string DeviceId { get; set; } = ""; }

[Route("/FollowUpB/BindRecorder", "POST")]
[Authenticated]
public sealed class BindRecorderRequest : IReturn<object> { public string DeviceId { get; set; } = ""; }

[Route("/FollowUpB/RevokeReceiverCredential", "POST")]
[Authenticated]
public sealed class RevokeReceiverCredentialRequest : IReturn<object> { }

[Route("/FollowUpB/Publish", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class PublishRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; public string Source { get; set; } = ""; public string VideoId { get; set; } = ""; }

[Route("/FollowUpB/Retire", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class RetireRequest : IReturn<object> { public string OwnerUserId { get; set; } = ""; }

[Route("/FollowUpB/DropNativeJob", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class DropNativeJobRequest : IReturn<object> { public long JobId { get; set; } }

internal sealed class RecordingController : ISessionController
{
    internal readonly ConcurrentQueue<string> Messages = new();
    private readonly IJsonSerializer _json;
    internal RecordingController(IJsonSerializer json) => _json = json;
    public bool IsSessionActive => true;
    public bool SupportsMediaControl => true;
    public int Priority => 100;
    public bool SupportsMessage(string name) => true;
    public Task SendMessage<T>(string name, string messageId, T data, CancellationToken cancellationToken)
    { Messages.Enqueue(name + "\n" + _json.SerializeToString(data!)); return Task.CompletedTask; }
}

public sealed partial class FixtureService : IService, IRequiresRequest
{
    public IRequest Request { get; set; } = null!;
    private static readonly ConcurrentDictionary<string, RecordingController> Recorders = new();
    private static object? _notificationRecorder;
    private readonly ILibraryManager _library;
    private readonly ISessionManager _sessions;
    private readonly IJsonSerializer _json;
    private readonly IUserManager _users;
    private readonly MediaBrowser.Model.IO.IFileSystem _files;
    private readonly IApplicationPaths _paths;
    private readonly IAuthorizationContext _authorization;
    private readonly IHttpResultFactory _results;
    public FixtureService(ILibraryManager library, ISessionManager sessions, IJsonSerializer json, IUserManager users, MediaBrowser.Model.IO.IFileSystem files, IApplicationPaths paths, IAuthorizationContext authorization, IHttpResultFactory results)
    { _library = library; _sessions = sessions; _json = json; _users = users; _files = files; _paths = paths; _authorization = authorization; _results = results; }
    private static Type Production(string name) => AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.YouTubePlugin")
        .GetType("Emby.YouTubePlugin." + name, true)!;
    private string Personal => Path.Combine(_paths.DataPath, "youtube-personal");
    private static object Create(Type type, params object?[] args) => Activator.CreateInstance(type, Any, null, args, null)!;
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Any)!.Invoke(target, args);
    // Actual production publication of one synthetic buffered video: profile
    // snapshot, journal, native AddVirtualFolder with creation hook, copy,
    // native indexing, bindings and activation. No Google/yt-dlp transport.
    private static readonly ConcurrentDictionary<Guid, bool> PublishedFixtureOwners = new();
    public async Task<object> Post(PublishRequest request)
    {
        var owner = _users.GetUserById(request.OwnerUserId);
        if (owner == null || !owner.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) || owner.Policy.IsAdministrator)
            throw new ArgumentException("Synthetic fixture owner only.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(request.VideoId, @"\A[A-Za-z0-9_-]{11}\z") || !File.Exists(request.Source)
            || !Path.GetFileName(request.Source).StartsWith("PrivateNativeVideo_", StringComparison.Ordinal)) throw new ArgumentException("Synthetic source only.");
        var snapshot = Call(Create(Production("PersonalYouTubeStore"), Personal), "Prepare", owner.Id)!;
        Guid G(string name) => (Guid)snapshot.GetType().GetProperty(name)!.GetValue(snapshot)!;
        var revision = (long)snapshot.GetType().GetProperty("Revision")!.GetValue(snapshot)!;
        var publisher = Create(Production("PersonalYouTubeNativePublisher"), Personal, _library);
        var preparing = Call(publisher, "CreatePreparingLibrary", snapshot, "YouTube " + G("GenerationId").ToString("N"))!;
        var buffer = Path.Combine(Personal, "buffer", owner.Id.ToString("N"), G("CollectionId").ToString("N"), G("GenerationId").ToString("N"));
        Directory.CreateDirectory(buffer);
        var path = Path.Combine(buffer, request.VideoId + ".mp4");
        File.Copy(request.Source, path, true);
        string hash; using (var input = File.OpenRead(path)) hash = Convert.ToHexString(System.Security.Cryptography.SHA256.Create().ComputeHash(input));
        var videoType = Production("PersonalYouTubeVideoBuffer").GetNestedType("BufferedVideo", Any)!;
        var video = Create(videoType, owner.Id, G("CollectionId"), G("GenerationId"), revision, request.VideoId, path, new FileInfo(path).Length, hash);
        var videos = Array.CreateInstance(videoType, 1); videos.SetValue(video, 0);
        var task = (Task)Call(publisher, "PublishInitialVideosAsync", snapshot, preparing, videos, _files, CancellationToken.None)!;
        await task.ConfigureAwait(false);
        var published = ((Array)task.GetType().GetProperty("Result")!.GetValue(task)!).Cast<object>().Single();
        File.Delete(path);
        var root = preparing.GetType().GetProperty("Root")!.GetValue(preparing)!;
        var item = _library.GetItemById((long)published.GetType().GetProperty("InternalId")!.GetValue(published)!)!;
        var rootItem = _library.GetItemById((long)root.GetType().GetProperty("InternalId")!.GetValue(root)!)!;
        var physical = _library.GetItemById(item.ParentId);
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", item.InternalId);
        var proofRecorded = proof != null && (Guid)Get(proof, "Owner")! == owner.Id
            && (Guid)Get(proof, "Collection")! == G("CollectionId") && (Guid)Get(proof, "Generation")! == G("GenerationId")
            && (Guid)Get(proof, "SourceGuid")! == item.Id && (string)Get(proof, "Sha256")! == hash;
        if (proofRecorded) PublishedFixtureOwners[owner.Id] = true;
        return new {
            ContentProofRecorded = proofRecorded,
            Generation = G("GenerationId").ToString("N"), RootId = rootItem.InternalId.ToString(), RootGuid = rootItem.Id.ToString("N"),
            VideoId = item.InternalId.ToString(), VideoGuid = item.Id.ToString("N"), MediaPath = preparing.GetType().GetProperty("MediaPath")!.GetValue(preparing),
            PhysicalFolderId = physical?.InternalId.ToString(), PhysicalFolderGuid = physical?.Id.ToString("N"), PhysicalFolderPath = physical?.Path,
            VideoPath = item.Path, Name = item.Name
        };
    }
    // The production lifecycle cleanup for revoked generations.
    public async Task<object> Post(RetireRequest request)
    {
        var owner = _users.GetUserById(request.OwnerUserId);
        var ownerId = owner?.Id ?? (Guid.TryParse(request.OwnerUserId, out var deleted) && PublishedFixtureOwners.ContainsKey(deleted)
            ? deleted : throw new ArgumentException("Known synthetic owner required."));
        if (owner == null)
        {
            // Terminal test teardown after actual native account deletion.
            // This is explicit fixture cleanup, not an automatic source-retirement claim.
            var store = Create(Production("PersonalYouTubeStore"), Personal);
            var profile = Call(store, "Read", ownerId)!;
            if ((string)Get(profile, "State")! != "Deleted") Call(store, "Delete", ownerId, (long)Get(profile, "Revision")!);
        }
        var lifecycle = Create(Production("PersonalYouTubeLifecycle"), Personal, _library, _users);
        await ((Task)Call(lifecycle, "CleanupAsync", ownerId, CancellationToken.None)!).ConfigureAwait(false);
        return new { Retired = true };
    }
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static Type Gate => AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.YouTubePlugin")
        .GetType("Emby.YouTubePlugin.PersonalYouTubeSyncGate", true)!;
    private static object? Get(object? value, string name) => value?.GetType().GetProperty(name, Any)?.GetValue(value);
    private static IEnumerable<object> Items(object? result) => ((System.Collections.IEnumerable?)Get(result, "Items"))?.Cast<object>() ?? Array.Empty<object>();

    public object Post(ForwardTimerRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        var item = _library.GetItemById(request.ItemId);
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId);
        if (item == null || proof == null) throw new ArgumentException("Attested synthetic source required.");
        var type = Native("Emby.LiveTV.RecordingNotifier");
        var notifier = ResolveNative(type);
        var handler = type.GetMethod("_liveTvManager_TimerCreated", Any)!;
        var eventType = handler.GetParameters()[1].ParameterType;
        var timerEvent = Activator.CreateInstance(eventType.GetGenericArguments()[0])!;
        var timerProperty = timerEvent.GetType().GetProperty("Timer")!;
        var timer = Activator.CreateInstance(timerProperty.PropertyType)!;
        timer.GetType().GetProperty("Id")!.SetValue(timer, request.Stamp);
        timer.GetType().GetProperty("ProgramId")!.SetValue(timer, item.InternalId.ToString());
        timerProperty.SetValue(timerEvent, timer);
        var args = Activator.CreateInstance(eventType, timerEvent)!;
        // Execute the real nongeneric producer, including its patched call
        // to the generic async helper. No recording or external message.
        handler.Invoke(notifier, new object?[] { null, args });
        return new { Submitted = true };
    }
    public object Get(NativeCacheItemsRequest request)
    {
        var read = Production("PersonalYouTubeItemListGate").GetMethod("NativeRead", Any)!.MakeGenericMethod(typeof(object));
        return read.Invoke(null, new object[] { (Func<object>)(() => {
            var folder = _library.GetVirtualFolders().Single(value => value.ItemId == request.LibraryId.ToString());
            var cache = Path.GetFullPath(Path.Combine(_paths.ProgramDataPath,"sync")) + Path.DirectorySeparatorChar;
            if (!folder.Name.StartsWith("B private Sync cache alias",StringComparison.Ordinal) || folder.Locations.Length != 1
                || !Path.GetFullPath(folder.Locations[0]).StartsWith(cache,StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Owned cache-alias control required.");
            return _library.GetItemList(new InternalItemsQuery { AncestorIds=new[] { request.LibraryId },Recursive=true,IncludeItemTypes=new[] { "Video" } })
                .Select(item=>new { Id=item.InternalId.ToString(),Guid=item.Id.ToString("N") }).ToArray();
        }) })!;
    }
    public object Get(NativeLibrariesRequest request)
    {
        // Read storage registration, not the HTTP visibility projection. A
        // hidden historical alias must still be proven and cleaned by ID.
        var read = Production("PersonalYouTubeItemListGate").GetMethod("NativeRead", Any)!.MakeGenericMethod(typeof(object));
        return read.Invoke(null, new object[] { (Func<object>)(() => {
            var method = _library.GetType().GetMethod("GetVirtualFolders", new[] { typeof(User), typeof(bool), typeof(CancellationToken) })!;
            return method.Invoke(_library, new object?[] { null, false, CancellationToken.None })!;
        }) })!;
    }
    public object Get(SyncJobsRequest request)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.Sync.SyncManager")).First(t => t != null)!;
        var manager = type.GetField("Current", Any)!.GetValue(null)!;
        var jobsMethod = type.GetMethods().Single(m => m.Name == "GetJobs");
        var jobQuery = Activator.CreateInstance(jobsMethod.GetParameters()[0].ParameterType)!;
        var itemsMethod = type.GetMethods().Single(m => m.Name == "GetJobItems");
        return Items(jobsMethod.Invoke(manager, new[] { jobQuery, (object)CancellationToken.None })).Select(job =>
        {
            var query = Activator.CreateInstance(itemsMethod.GetParameters()[0].ParameterType)!;
            query.GetType().GetProperty("JobId")!.SetValue(query, Get(job, "Id"));
            var items = Items(itemsMethod.Invoke(manager, new[] { query, (object)CancellationToken.None })).ToArray();
            return new {
                Id = Get(job, "Id")?.ToString(), ItemId = Get(job, "ItemId")?.ToString(), UserId = Get(job, "UserId")?.ToString(),
                Category = Get(job, "Category")?.ToString(), TargetId = Get(job, "TargetId")?.ToString(),
                Items = items.Select(item => new {
                    Id = Get(item, "Id")?.ToString(), ItemId = Get(item, "ItemId")?.ToString(), Status = Get(item, "Status")?.ToString(),
                    OutputPath = Get(item, "OutputPath") as string, TemporaryPath = Get(item, "TemporaryPath") as string
                }).ToArray()
            };
        }).ToArray();
    }
    // Simulate loss of native rows without any native filesystem cleanup.
    // Only a synthetic fixture owner's job under this server's Sync cache.
    public object Post(DropNativeJobRequest request)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.Sync.SyncManager")).First(t => t != null)!;
        var manager = type.GetField("Current", Any)!.GetValue(null)!;
        var repository = type.GetField("SyncRepository", Any)!.GetValue(manager)!;
        var job = repository.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!
            .Invoke(repository, new object[] { request.JobId, CancellationToken.None }) ?? throw new ArgumentException("Synthetic job missing.");
        var user = _users.GetUserById((long)Get(job, "UserId")!);
        if (user == null || !user.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) || user.Policy.IsAdministrator)
            throw new ArgumentException("Synthetic owner required.");
        var queryType = type.Assembly.GetType("Emby.Server.Sync.Model.SyncJobItemQuery", true)!;
        var query = Activator.CreateInstance(queryType)!; queryType.GetProperty("JobId")!.SetValue(query, request.JobId);
        var result = repository.GetType().GetMethod("GetJobItems", new[] { queryType, typeof(CancellationToken) })!
            .Invoke(repository, new object[] { query, CancellationToken.None });
        var items = Items(result).ToArray();
        foreach (var item in items)
            repository.GetType().GetMethod("DeleteJobItem")!.Invoke(repository, new[] { Get(item, "Id") });
        repository.GetType().GetMethod("DeleteJob")!.Invoke(repository, new object[] { request.JobId });
        var remaining = repository.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!
            .Invoke(repository, new object[] { request.JobId, CancellationToken.None });
        return new { NativeJobGone = remaining == null, NativeItemsRemoved = items.Length, FilesystemCleanupInvoked = false };
    }
    public object Get(GateRequest request) => Gate.GetMethod("Snapshot", Any)!.Invoke(null, null)!;
    public object Get(EventsRequest request) => Production("PersonalYouTubeEventGate").GetMethod("Snapshot", Any)!.Invoke(null, null)!;
    public object Get(SessionsRequest request) => Production("PersonalYouTubeSessionGate").GetMethod("Snapshot", Any)!.Invoke(null, null)!;
    public object Post(SessionsRequest request)
    {
        Production("PersonalYouTubeSessionGate").GetMethod("Install", Any)!.Invoke(null, new object[] { _library, _authorization, Personal, _results });
        return Get(request);
    }
    public object Get(GlobalRequest request) => Production("PersonalYouTubeGlobalOutputGate").GetMethod("Snapshot", Any)!.Invoke(null, null)!;
    public object Post(GlobalRequest request)
    {
        Production("PersonalYouTubeGlobalOutputGate").GetMethod("Install", Any)!.Invoke(null, new object[] { _library, Personal });
        return Get(request);
    }
    private static Type Native(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).Single(t => t != null)!;
    private static object ResolveNative(Type type)
    {
        var contract = type.GetInterfaces().FirstOrDefault(i => i.Name == "I" + type.Name) ?? type;
        return Production("Plugin").GetMethod("ResolveService", Any)!.MakeGenericMethod(contract).Invoke(null, new object?[] { null })
            ?? throw new InvalidOperationException("Native fixture service unavailable.");
    }
    public object Post(NotificationRecorderRequest request)
    {
        var managerType = Native("Emby.Notifications.NotificationManager");
        var manager = ResolveNative(managerType);
        var field = managerType.GetField("Notifiers", Any)!;
        if (_notificationRecorder != null) throw new InvalidOperationException("Recorder already attached.");
        var contract = Native("Emby.Notifications.INotifier");
        var recorder = typeof(DispatchProxy).GetMethods().Single(method => method.Name == "Create" && method.IsGenericMethodDefinition)
            .MakeGenericMethod(contract, typeof(NotificationRecorder)).Invoke(null, null)!;
        var infoType = Native("Emby.Notifications.NotificationInfo");
        var info = Activator.CreateInstance(infoType)!;
        var eventIds = new[] { "ItemAddedEventId", "ItemUpdatedEventId", "ItemRemovedEventId" }
            .Select(name => (string)managerType.GetField(name, Any)!.GetValue(manager)!).ToArray();
        foreach (var pair in new Dictionary<string, object> { ["Id"] = Guid.NewGuid().ToString("N"), ["FriendlyName"] = "B native event recorder", ["Enabled"] = true,
            ["EventIds"] = eventIds, ["UserIds"] = Array.Empty<string>(), ["DeviceIds"] = Array.Empty<string>(), ["LibraryIds"] = Array.Empty<string>() })
            infoType.GetProperty(pair.Key)!.SetValue(info, pair.Value);
        var configuration = Array.CreateInstance(infoType, 1); configuration.SetValue(info, 0);
        ((NotificationRecorder)recorder).Configuration = configuration;
        var all = ((Array)field.GetValue(manager)!).Cast<object>().Append(recorder).ToArray();
        var next = Array.CreateInstance(contract, all.Length);
        for(var i = 0; i < all.Length; i++) next.SetValue(all[i], i);
        field.SetValue(manager, next); _notificationRecorder = recorder;
        return new { Attached = true, Events = eventIds.Length };
    }
    public object Get(NotificationRecorderRequest request) => new { Items = (_notificationRecorder as NotificationRecorder)?.Items.ToArray() ?? Array.Empty<string>() };
    public object Delete(NotificationRecorderRequest request)
    {
        var type = Native("Emby.Notifications.NotificationManager"); var manager = ResolveNative(type); var field = type.GetField("Notifiers", Any)!;
        var all = ((Array)field.GetValue(manager)!).Cast<object>().Where(value => !ReferenceEquals(value, _notificationRecorder)).ToArray();
        var next = Array.CreateInstance(Native("Emby.Notifications.INotifier"), all.Length);
        for(var i = 0; i < all.Length; i++) next.SetValue(all[i], i);
        field.SetValue(manager, next); _notificationRecorder = null;
        return new { Detached = true };
    }
    public async Task<object> Post(GlobalControlRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        var item = _library.GetItemById(request.ItemId);
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId);
        var owner = proof == null ? null : _users.GetUserById((Guid)Get(proof, "Owner")!);
        if (item is not Video || (!item.Name.StartsWith("PrivateNativeVideo_", StringComparison.Ordinal)
            && owner?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true)) throw new ArgumentException("Synthetic fixture video required.");
        if (request.GenerationOnly && proof == null) throw new ArgumentException("Attested generation required.");
        var title = "B_Global_" + request.Stamp + (request.GenerationOnly ? "_" + ((Guid)Get(proof, "Generation")!).ToString("N") : "");
        var activityType = Native("Emby.ActivityLog.ActivityManager");
        var activity = ResolveNative(activityType);
        var entry = new MediaBrowser.Model.Activity.ActivityLogEntry { Name = title, Type = "BIsolatedControl", ItemId = request.GenerationOnly ? "" : item.InternalId.ToString(), Date = DateTimeOffset.UtcNow };
        if (request.Historical)
        {
            if (!request.ActivityOnly || proof == null) throw new ArgumentException("Attested historical activity fixture required.");
            // Simulate a pre-existing DB row without disabling the production
            // creation/read guards. Only this attested synthetic item is seeded.
            var repository = activityType.GetField("_repo", Any)!.GetValue(activity)!;
            var create = repository.GetType().GetMethod("Create", Any)!;
            if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(create.GetMethodBody()!.GetILAsByteArray()!))
                != "F08091465C6D610DF28D84A5904FEE3A456C932FFA75EA7C870E35871B54912A") throw new InvalidOperationException("Unsupported historical fixture repository.");
            create.Invoke(repository, new object[] { entry });
            var query = repository.GetType().GetMethods(Any).Single(m => m.Name == "GetActivityLogEntries" && m.GetParameters().Length == 6);
            var result = (MediaBrowser.Model.Querying.QueryResult<MediaBrowser.Model.Activity.ActivityLogEntry>)query.Invoke(repository,
                new object?[] { null, null, null, null, true, CancellationToken.None })!;
            var historical = result.Items.Single(value => value.Name == title);
            return new { ActivitySubmitted = true, ActivityName = title, HistoricalStored = true, HistoricalId = historical.Id };
        }
        activityType.GetMethod("Create", Any)!.Invoke(activity, new object[] { entry });
        if (request.ActivityOnly) return new { ActivitySubmitted = true, ActivityName = title };
        var managerType = Native("Emby.Notifications.NotificationManager");
        var manager = ResolveNative(managerType);
        var notificationType = Native("Emby.Notifications.NotificationInfo");
        var notification = Activator.CreateInstance(notificationType)!;
        foreach (var pair in new Dictionary<string, object> { ["Id"] = request.Stamp, ["FriendlyName"] = "B isolated control", ["Enabled"] = true,
            ["EventIds"] = new[] { "b.isolated.control" }, ["UserIds"] = Array.Empty<string>(), ["DeviceIds"] = Array.Empty<string>(), ["LibraryIds"] = Array.Empty<string>() })
            notificationType.GetProperty(pair.Key)!.SetValue(notification, pair.Value);
        var notifications = Array.CreateInstance(notificationType, 1); notifications.SetValue(notification, 0);
        var rawType = Native("Emby.Notifications.NotificationRequest");
        var raw = Activator.CreateInstance(rawType)!;
        rawType.GetProperty("Title")!.SetValue(raw, title); rawType.GetProperty("Item")!.SetValue(raw, request.GenerationOnly ? null : item);
        rawType.GetProperty("EventId")!.SetValue(raw, "b.isolated.control");
        var recorder = typeof(DispatchProxy).GetMethods().Single(method => method.Name == "Create" && method.IsGenericMethodDefinition)
            .MakeGenericMethod(Native("Emby.Notifications.INotifier"), typeof(NotificationRecorder)).Invoke(null, null)!;
        managerType.GetMethods(Any).Single(m => m.Name == "SendNotification" && m.GetParameters().Length == 4)
            .Invoke(manager, new object[] { recorder, notifications, raw, false });
        var until = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < until && ((NotificationRecorder)recorder).Titles.IsEmpty) await Task.Delay(50);
        return new { NotificationDeliveries = ((NotificationRecorder)recorder).Titles.Count(value => value == title), ActivitySubmitted = true };
    }
    public object Post(EventsRequest request)
    {
        Production("PersonalYouTubeEventGate").GetMethod("Install", Any)!.Invoke(null, new object[] { _library, Personal });
        return Get(request);
    }
    public async Task<object> Post(EmitRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        var users = request.UserIds.Select(id => _users.GetUserById(id)).ToArray();
        if (users.Length == 0 || users.Any(user => user == null || !user.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal)))
            throw new ArgumentException("Synthetic recipients only.");
        foreach (var id in request.ItemIds)
        {
            var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", id);
            if (proof == null || !users.Any(user => user.Id == (Guid)Get(proof, "Owner")!))
                throw new ArgumentException("Attested synthetic publication only.");
        }
        var payload = new { ItemsAdded = request.ItemIds.Select(id => id.ToString()).ToArray(),
            ItemsUpdated = request.ItemIds.Select(id => id.ToString()).ToArray(), FixtureControlStamp = request.Stamp };
        var recipients = users.Select(user => user.InternalId).ToArray();
        var factoryCalls = 0;
        if (request.Public)
        {
            if (request.ItemIds.Length != 0 || request.Factory || request.Typed || request.NoRecipients) throw new ArgumentException("Public marker only.");
            await _sessions.SendMessageToUserSessions(recipients, "BPublicControl", new { Stamp = request.Stamp }, CancellationToken.None);
            return new { Sent = true, FactoryCalls = 0 };
        }
        if (request.NoRecipients && !request.Factory) throw new ArgumentException("No-recipient control requires factory delivery.");
        if (request.Factory)
        {
            if (request.NoRecipients) recipients = Array.Empty<long>();
            await _sessions.SendMessageToUserSessions<MediaBrowser.Model.Entities.LibraryUpdateInfo>(recipients, request.NoRecipients ? "BEmptyFactory" : "LibraryChanged", () => {
                Interlocked.Increment(ref factoryCalls);
                return (MediaBrowser.Model.Entities.LibraryUpdateInfo)_json.DeserializeFromString(_json.SerializeToString(payload), typeof(MediaBrowser.Model.Entities.LibraryUpdateInfo));
            }, CancellationToken.None);
        }
        else if (request.Typed)
            await _sessions.SendMessageToUserSessions(recipients, "LibraryChanged",
                (MediaBrowser.Model.Entities.LibraryUpdateInfo)_json.DeserializeFromString(_json.SerializeToString(payload), typeof(MediaBrowser.Model.Entities.LibraryUpdateInfo)), CancellationToken.None);
        else await _sessions.SendMessageToUserSessions(recipients, "LibraryChanged", payload, CancellationToken.None);
        return new { Sent = true, FactoryCalls = factoryCalls };
    }
    public async Task<object> Post(EmitJobRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _) || !request.DeviceId.StartsWith("followup-b-", StringComparison.Ordinal)) throw new ArgumentException("Synthetic device and stamp required.");
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.Sync.SyncManager")).First(t => t != null)!;
        var manager = type.GetField("Current", Any)!.GetValue(null)!;
        var repository = type.GetField("SyncRepository", Any)!.GetValue(manager)!;
        var raw = repository.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!
            .Invoke(repository, new object[] { request.JobId, CancellationToken.None }) ?? throw new ArgumentException("Job missing.");
        var owner = _users.GetUserById((long)Get(raw, "UserId")!);
        if (owner == null || !owner.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal)) throw new ArgumentException("Synthetic job required.");
        if (!_sessions.Sessions.Any(session => session.DeviceId == request.DeviceId && _users.GetUserById(session.UserInternalId)?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) == true))
            throw new ArgumentException("Synthetic recipient required.");
        var job = (MediaBrowser.Model.Sync.SyncJob)_json.DeserializeFromString(_json.SerializeToString(raw), typeof(MediaBrowser.Model.Sync.SyncJob));
        job.Name = "BEvent_" + request.Stamp;
        job.ItemId = 0; job.RequestedItemIds = Array.Empty<long>();
        await _sessions.SendMessageToUserDeviceAndAdminSessions(request.DeviceId, "SyncJobUpdated", job, CancellationToken.None);
        return new { Sent = true, DirectSourceIdsOmitted = true };
    }
    public async Task<object> Post(AdminControlRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        await _sessions.SendMessageToAdminSessions("BPublicControl", new { Stamp = request.Stamp }, CancellationToken.None);
        return new { Sent = true };
    }
    public object Post(SweepRequest request) { Gate.GetMethod("Sweep", Any)!.Invoke(null, null); return Get(new GateRequest()); }
    // Native ItemUpdated events, as from a metadata edit: the server's own
    // LibraryChangedNotifier builds and sends the per-user message.
    public object Post(TouchItemsRequest request)
    {
        var touched = 0;
        foreach (var id in request.ItemIds)
        {
            var item = _library.GetItemById(id);
            var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", id);
            var proofOwner = proof == null ? null : _users.GetUserById((Guid)Get(proof, "Owner")!);
            if (item is not Video || (!item.Name.StartsWith("PrivateNativeVideo_", StringComparison.Ordinal)
                && (proofOwner == null || !proofOwner.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal))))
                throw new ArgumentException("Synthetic fixture videos only.");
            item.Overview = "followup-b " + Guid.NewGuid().ToString("N");
            _library.UpdateItem(item, item.GetParent(), ItemUpdateType.MetadataEdit, null);
            touched++;
        }
        return new { Touched = touched };
    }
    public object Post(RevokeReceiverCredentialRequest request)
    {
        var auth = _authorization.GetAuthorizationInfo(Request);
        var user = auth.User;
        if (user?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true) throw new ArgumentException("Synthetic credential only.");
        var sessionContext = (ISessionContext)Production("Plugin").GetMethod("ResolveService", Any)!
            .MakeGenericMethod(typeof(ISessionContext)).Invoke(null, new object?[] { null })!;
        var session = sessionContext.GetSession(Request);
        var repository = (MediaBrowser.Controller.Security.IAuthenticationRepository)Production("Plugin").GetMethod("ResolveService", Any)!
            .MakeGenericMethod(typeof(MediaBrowser.Controller.Security.IAuthenticationRepository)).Invoke(null, new object?[] { null })!;
        var entries = repository.Get(new MediaBrowser.Controller.Security.AuthenticationInfoQuery { AccessToken = auth.Token, IsActive = true }).Items;
        if (entries.Length != 1 || entries[0].UserId != user.InternalId) throw new ArgumentException("Exact synthetic credential required.");
        repository.SetInactive(entries[0]);
        return new { Inactive = !repository.Get(new MediaBrowser.Controller.Security.AuthenticationInfoQuery { AccessToken = auth.Token, IsActive = true }).Items.Any(),
            SessionRetained = _sessions.Sessions.Any(current => ReferenceEquals(current, session)), AccountRetained = _users.GetUserById(user.Id) != null };
    }
    public object Post(BindRecorderRequest request)
    {
        var user = _authorization.GetAuthorizationInfo(Request).User;
        if (user?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true
            || !request.DeviceId.StartsWith("followup-b-", StringComparison.Ordinal)
            || !Recorders.TryGetValue(request.DeviceId, out var recorder)) throw new ArgumentException("Synthetic authenticated receiver required.");
        var session = _sessions.Sessions.Single(s => s.DeviceId == request.DeviceId && s.UserInternalId == user.InternalId);
        var bound = (bool)Production("PersonalYouTubeEventGate").GetMethods(Any)
            .Single(method => method.Name == "BindReceiver" && method.GetParameters()[2].ParameterType == typeof(IRequest))
            .Invoke(null, new object[] { session, recorder, Request })!;
        return new { Bound = bound };
    }
    public object Post(RecorderRequest request)
    {
        if (!request.DeviceId.StartsWith("followup-b-", StringComparison.Ordinal)) throw new ArgumentException("Fixture device only.");
        var sessions = _sessions.Sessions.Where(s => s.DeviceId == request.DeviceId).ToArray();
        if (sessions.Length != 1) throw new InvalidOperationException("Fixture session missing.");
        var recorder = Recorders.GetOrAdd(request.DeviceId, _ => new RecordingController(_json));
        sessions[0].SessionControllers = new ISessionController[] { recorder }.Concat(sessions[0].SessionControllers.Where(c => c != recorder)).ToArray();
        return new { Attached = true, Controllers = sessions[0].SessionControllers.Select(c => c.GetType().Name).ToArray() };
    }
    public object Get(RecorderRequest request)
        => new { Messages = Recorders.TryGetValue(request.DeviceId, out var recorder) ? recorder.Messages.ToArray() : Array.Empty<string>() };
    public object Delete(RecorderRequest request)
    {
        foreach (var session in _sessions.Sessions.Where(s => s.DeviceId == request.DeviceId))
            session.SessionControllers = session.SessionControllers.Where(c => c is not RecordingController).ToArray();
        Recorders.TryRemove(request.DeviceId, out _);
        return new { Removed = true };
    }
}
