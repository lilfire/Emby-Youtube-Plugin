using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Inputs without an item-reference contract of their own: Sync/offline,
// live streams, outbound session messages, server-wide notifications and
// DLNA. Support model: private personal content is not offered through any
// of them, also not to its owner. Private items never become Sync job
// items or live streams, so no derived Sync file or live stream of private
// content exists; jobs and outputs from before this model are cancelled
// natively and orphaned Sync folders are removed. Messages are filtered per
// recipient before they are written; server-wide notification/activity
// sinks drop events about private items; DLNA has no authenticated owner and
// queries run with every private source excluded.
internal static class PersonalYouTubeDeviceGate
{
    private const string Owner = "emby.youtubeplugin.personal-device";
    private static readonly object Gate = new();
    private static readonly List<(MethodBase Method, string? Prefix, string? Postfix, string? Finalizer)> Hooks = new();
    private static Type? _harmony;
    private static ILibraryManager? _library;
    private static IAuthorizationContext? _authorization;
    private static PersonalYouTubeNativeAccess? _access;
    private static string? _directory;
    private static IJsonSerializer? _json;
    private static bool _installed, _dlnaPresent, _dlnaInstalled;
    private static string _error = "NotInitialized";
    private static long _syncDenied, _liveDenied, _messagesFiltered, _messagesDropped, _notificationsDropped, _sessionsDenied, _dlnaScopes;
    private static long _cancelledJobs, _cancelledItems, _orphansRemoved, _orphansSkipped, _sweeps;
    private static string _lastSweepError = "";
    private static readonly object SweepGate = new();
    internal sealed record State(bool Installed, string Error, bool DlnaPresent, bool DlnaInstalled, long SyncDenied, long LiveDenied,
        long MessagesFiltered, long MessagesDropped, long NotificationsDropped, long SessionsDenied, long DlnaScopes,
        long Sweeps, long CancelledJobs, long CancelledItems, long OrphansRemoved, long OrphansSkipped, string LastSweepError);
    internal static State Snapshot()
    {
        var installed = _installed;
        if (installed) { try { RequireAvailable(); } catch (Exception) { installed = false; } }
        return new(installed, installed ? "" : _installed ? "PatchLost" : _error, _dlnaPresent, _dlnaInstalled,
            Interlocked.Read(ref _syncDenied), Interlocked.Read(ref _liveDenied), Interlocked.Read(ref _messagesFiltered),
            Interlocked.Read(ref _messagesDropped), Interlocked.Read(ref _notificationsDropped), Interlocked.Read(ref _sessionsDenied),
            Interlocked.Read(ref _dlnaScopes), Interlocked.Read(ref _sweeps), Interlocked.Read(ref _cancelledJobs),
            Interlocked.Read(ref _cancelledItems), Interlocked.Read(ref _orphansRemoved), Interlocked.Read(ref _orphansSkipped),
            Volatile.Read(ref _lastSweepError));
    }
    internal static bool Installed() => Snapshot().Installed;
    private static ResourceNotFoundException Denied() => new("Item not found.");
    private static string Hash(MethodBase method) => Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type NativeType(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name)).Single(type => type != null)!;
    private static MethodInfo Method(Type type, string name, int parameters, string hash, Func<MethodInfo, bool>? match = null)
    {
        var method = type.GetMethods(All).Single(value => value.Name == name && value.GetParameters().Length == parameters && (match?.Invoke(value) ?? true));
        if (Hash(method) != hash) throw new InvalidOperationException("Unsupported native contract: " + type.Name + "." + name);
        return method;
    }

    internal static State Install(ILibraryManager library, IAuthorizationContext authorization, string directory)
    {
        lock (Gate)
        {
            if (_installed) return Snapshot();
            try
            {
                _library = library; _authorization = authorization; _directory = directory; _access = new(directory, library);
                _json = Plugin.ResolveService<IJsonSerializer>() ?? throw new InvalidOperationException("Json serializer unavailable.");
                var planned = new List<(MethodBase, string?, string?, string?)>();
                // Sync: item expansion, job/item creation, preparation entry.
                var processor = NativeType("Emby.Server.Sync.SyncJobProcessor");
                var repository = NativeType("Emby.Server.Sync.SyncRepository");
                var manager = NativeType("Emby.Server.Sync.SyncManager");
                planned.Add((Method(processor, "GetItemIdsForSync", 11, "9B4DEF907F84A0C6EB327360397A491473CBD445D66793D12905D9A8B80298EC"), null, nameof(AfterSyncItemIds), null));
                planned.Add((Method(processor, "ProcessJobItem", 4, "1F00181840447BB104ABC54C484558C854568F805E708CFD1AF01F7ACB481E8F"), nameof(BeforeProcessJobItem), null, null));
                planned.Add((Method(processor, "Sync", 2, "A87E36B6B15B8D25F3BE3CF0F278192FABCAF2A1733A57D6BDC09E116EB8C59B"), nameof(BeforeSyncPreparation), null, null));
                planned.Add((Method(repository, "Create", 1, "7995A8B2E6AEF4C8B670125F1B7475E52B49EDCD2DBB404078A0689AF3CEF9A1"), nameof(BeforeCreateJobItem), null, null));
                planned.Add((Method(repository, "Save", 1, "6988A3080E64FE07BF4E8A4A499665A49DF7027050C518382E15F2D66A4A7D76"), nameof(BeforeSaveJob), null, null));
                // Called natively by the sweep; their semantics are audited too.
                Method(manager, "CancelJob", 3, "495BEAD78A7DCAFE1730E5CADD5ED897CF435C8F611FEB125FB0F2DA08466C9C");
                Method(manager, "CancelJobItem", 2, "59B9CEB4FE45EC29F650735D270D6AD2D2950FE2938F835A0931159FFAF6F25B", m => m.GetParameters()[1].ParameterType == typeof(bool));
                Method(manager, "GetJobs", 2, "A601C11A413F1AB3BC90D957A9550CEAACC30499FD62670C86DC76AD2B16F9FC");
                Method(manager, "GetJobItems", 2, "AC37684BDBE393F5B14A097B55C94FAC56B8E609854929C326D3B46F7A9D23DC");
                Method(manager, "GetJob", 2, "EAAAFEEFB1612F7D3B9D01A51EA5A0EB3815B24E1855BE08F7973B63C6369915");
                Method(manager, "GetJobItem", 2, "42D03E8607173552B1C658190CE9C8C3C3E03C4F989AC124632712D91F77057A");
                // Live streams: dynamic sources and the open-stream registry.
                var sources = NativeType("Emby.Server.Implementations.Library.MediaSourceManager");
                planned.Add((Method(sources, "GetDynamicMediaSources", 3, "832907085153B647560E923D150A199C3AFDBD7F6AEF4717F1861B2867591BCC"), nameof(BeforeDynamicSources), null, null));
                planned.Add((Method(sources, "AddOrUpdateStream", 2, "7F85D0E32E261CC841A3880F2687FBFCB0F7148BDF89C1E6D141219499DF0AD1"), nameof(BeforeOpenStream), null, null));
                Method(sources, "GetLiveStreamMediaSource", 1, "9CDF32795E4B5E422E142177D67364DE954A75909CF8E267DE10548B21A3D5A6");
                // Outbound messages: every WebSocket text write, and every
                // session-controller message (push, Roku, DLNA PlayTo).
                var socket = NativeType("Emby.Server.Implementations.HttpServer.WebSocketConnection");
                planned.Add((Method(socket, "SendAsync", 2, "8EA06EC56793CADC8BE51ED038A0C894ABF332BB5F357A9624FA7B90D49CA774",
                    m => m.GetParameters()[0].ParameterType == typeof(ReadOnlyMemory<char>)), nameof(BeforeSocketText), null, null));
                var sessions = NativeType("Emby.Server.Implementations.Session.SessionManager");
                var send = Method(sessions, "SendMessageToSession", 5, "526B73583C497A63B1EA86510D33E015B2854E739994F0F14746695240192A3D");
                planned.Add((send.MakeGenericMethod(typeof(object)), nameof(BeforeSessionMessage), null, null));
                // Server-wide sinks: notifiers (activity log, webhooks, email)
                // and direct activity entries.
                var notifications = NativeType("Emby.Notifications.NotificationManager");
                planned.Add((Method(notifications, "SendNotification", 4, "5763DC4EAE3D907200CA058E8011A1633BC0018814706DDF0C4BA3F56FCB2B40"), nameof(BeforeNotification), null, null));
                var activity = NativeType("Emby.ActivityLog.ActivityManager");
                planned.Add((Method(activity, "Create", 1, "C856DE43014223B3AA1279B69C6516F8C051DBCAFDB4ACCF34AAA414FD792255"), nameof(BeforeActivity), null, null));
                // DLNA is an optional plugin. Present but unaudited: closed.
                var dlna = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("Emby.Dlna.ContentDirectory.ControlHandler")).FirstOrDefault(type => type != null);
                _dlnaPresent = dlna != null;
                if (dlna != null)
                {
                    try
                    {
                        var result = Method(dlna, "GetResult", 3, "133F8AF08A3D9FD30997BD70613B3C76B10948572897F96673D51B8AD9956B7C");
                        var objectId = Method(dlna, "GetItemFromObjectId", 2, "A32FFBBA448F3DAE7B071F6AFD03DDD4FBC5240CE52B1BD5452B48F2BB6572E1");
                        if (dlna.GetField("_user", All)?.FieldType != typeof(User)) throw new InvalidOperationException();
                        planned.Add((result, nameof(BeforeDlna), null, nameof(DlnaFinished)));
                        planned.Add((objectId, null, nameof(AfterDlnaObject), null));
                        _dlnaInstalled = true;
                    }
                    catch (Exception) { _dlnaInstalled = false; }
                }
                var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                _harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var instance = Activator.CreateInstance(_harmony, Owner)!;
                object? Callback(string? name)
                {
                    if (name == null) return null;
                    var result = Activator.CreateInstance(methodType, typeof(PersonalYouTubeDeviceGate).GetMethod(name, All)!)!;
                    methodType.GetField("priority")!.SetValue(result, 800); return result;
                }
                var patch = _harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5);
                foreach (var hook in planned)
                {
                    patch.Invoke(instance, new[] { hook.Item1, Callback(hook.Item2), Callback(hook.Item3), null, Callback(hook.Item4) });
                    Hooks.Add(hook);
                }
                _installed = true; _error = "";
                RequireAvailable();
                _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false); Sweep(); });
            }
            catch (Exception error) { _installed = false; _error = "UnsupportedDeviceContract:" + error.GetType().Name + ":" + error.Message; }
            return Snapshot();
        }
    }
    private static void RequireAvailable()
    {
        if (!_installed || _harmony == null || Hooks.Count == 0) throw Denied();
        foreach (var hook in Hooks)
        {
            var info = _harmony.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, new object[] { hook.Method });
            foreach (var (field, callback) in new[] { ("Prefixes", hook.Prefix), ("Postfixes", hook.Postfix), ("Finalizers", hook.Finalizer) })
            {
                if (callback == null) continue;
                var patches = info?.GetType().GetField(field)!.GetValue(info) as System.Collections.IEnumerable;
                if (patches == null || !patches.Cast<object>().Any(p => (string?)p.GetType().GetField("owner")!.GetValue(p) == Owner
                    && (MethodInfo?)p.GetType().GetProperty("PatchMethod")!.GetValue(p) == typeof(PersonalYouTubeDeviceGate).GetMethod(callback, All)))
                    throw Denied();
            }
        }
    }

    // ---- Classification ---------------------------------------------------
    private static object? Get(object? value, string name) => value?.GetType().GetProperty(name, All)?.GetValue(value);
    private static long Long(object? value) => value switch { long number => number, int number => number, string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number, _ => 0 };
    // A private ordinary item (or its absent registered alias). Metadata
    // index records are not private content by themselves.
    private static bool IsPrivate(BaseItem item)
        => !PersonalYouTubeNativeAccess.ListContext.IsMetadata(item) && _access!.DecideItem(item, null) != Access.Unknown;
    private static bool IsPrivateReference(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return false;
        BaseItem? item = null;
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number > 0) item = _library!.GetItemById(number);
        else if (Guid.TryParse(reference, out var guid) && guid != Guid.Empty) item = _library!.GetItemById(guid);
        else return false;
        return item == null ? _access!.DecideReference(reference, null) != Access.Unknown : IsPrivate(item);
    }
    private static bool IsPrivateId(long id) => id > 0 && IsPrivateReference(id.ToString(CultureInfo.InvariantCulture));
    private static bool SafePrivate(Func<bool> test) { try { return test(); } catch (Exception) { return true; } }
    private static bool IsPrivateSource(object? source)
    {
        if (source == null) return false;
        var path = Get(source, "Path") as string;
        if (!string.IsNullOrEmpty(path) && !(Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile))
        {
            var canonical = Path.GetFullPath(path);
            if (new PersonalYouTubePublicationJournal(_directory!).IsPrivatePath(canonical)) return true;
            var item = _library!.FindByPath(canonical, false);
            if (item != null && IsPrivate(item)) return true;
        }
        foreach (var name in new[] { "Id", "ItemId" })
        {
            var value = Get(source, name)?.ToString();
            if (value == null) continue;
            if (value.StartsWith("mediasource_", StringComparison.OrdinalIgnoreCase)) value = value[12..];
            if (IsPrivateReference(value)) return true;
        }
        return false;
    }

    // ---- Sync ---------------------------------------------------------------
    private static void AfterSyncItemIds(ref long[] __result)
    {
        if (__result == null || __result.Length == 0) return;
        try
        {
            var context = _access!.CreateListContext(null, new Dictionary<long, BaseItem>());
            __result = __result.Where(id =>
            {
                var item = _library!.GetItemById(id);
                return item != null && (PersonalYouTubeNativeAccess.ListContext.IsMetadata(item) || context.DecideOrdinary(item) == Access.Unknown);
            }).ToArray();
        }
        catch (Exception) { __result = Array.Empty<long>(); }
    }
    private static void BeforeCreateJobItem(object __0)
    {
        if (SafePrivate(() => IsPrivateId(Long(Get(__0, "ItemId"))))) { Interlocked.Increment(ref _syncDenied); throw Denied(); }
    }
    // Only a new job. Native status updates of existing jobs must keep
    // working so that the sweep can cancel jobs from before this model.
    private static void BeforeSaveJob(object __0)
    {
        if (Long(Get(__0, "Id")) != 0) return;
        if (SafePrivate(() => IsPrivateId(Long(Get(__0, "ItemId"))) || IsPrivateId(Long(Get(__0, "ParentId")))
            || (Get(__0, "RequestedItemIds") as long[] ?? Array.Empty<long>()).Any(IsPrivateId)))
        { Interlocked.Increment(ref _syncDenied); throw Denied(); }
    }
    private static bool BeforeProcessJobItem(object __0, ref Task __result)
    {
        if (!SafePrivate(() => IsPrivateId(Long(Get(__0, "ItemId"))))) return true;
        Interlocked.Increment(ref _syncDenied);
        try { CancelJobItem(__0); Interlocked.Increment(ref _cancelledItems); }
        catch (Exception error) { Volatile.Write(ref _lastSweepError, "process:" + error.GetType().Name); }
        __result = Task.CompletedTask;
        return false;
    }
    private static void BeforeSyncPreparation() => Sweep();
    private static object? SyncManager() => NativeType("Emby.Server.Sync.SyncManager").GetField("Current", All)?.GetValue(null);
    private static void CancelJobItem(object jobItem)
    {
        var manager = SyncManager() ?? throw new InvalidOperationException();
        manager.GetType().GetMethods(All).Single(m => m.Name == "CancelJobItem" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType == typeof(bool))
            .Invoke(manager, new[] { jobItem, (object)true });
    }
    private static object[] Items(object? queryResult) => (Get(queryResult, "Items") as Array)?.Cast<object>().ToArray() ?? Array.Empty<object>();
    private static object[] JobItems(object manager, long jobId)
    {
        var queryType = NativeType("Emby.Server.Sync.Model.SyncJobItemQuery");
        var query = Activator.CreateInstance(queryType)!;
        queryType.GetProperty("JobId")!.SetValue(query, jobId);
        queryType.GetProperty("AddMetadata")!.SetValue(query, false);
        return Items(manager.GetType().GetMethod("GetJobItems", new[] { queryType, typeof(CancellationToken) })!.Invoke(manager, new[] { query, CancellationToken.None }));
    }
    private static object[] Jobs(object manager)
    {
        var queryType = NativeType("Emby.Server.Sync.Model.SyncJobQuery");
        var query = Activator.CreateInstance(queryType)!;
        queryType.GetProperty("EnableTotalRecordCount")!.SetValue(query, false);
        return Items(manager.GetType().GetMethod("GetJobs", new[] { queryType, typeof(CancellationToken) })!.Invoke(manager, new[] { query, CancellationToken.None }));
    }
    private static bool JobPrivate(object job, object[] items)
        => IsPrivateId(Long(Get(job, "ItemId"))) || IsPrivateId(Long(Get(job, "ParentId")))
            || (Get(job, "RequestedItemIds") as long[] ?? Array.Empty<long>()).Any(IsPrivateId)
            || items.Any(item => IsPrivateId(Long(Get(item, "ItemId"))));
    // Cancels Sync jobs/items of private content natively (which removes their
    // temporary output folders) and removes Sync folders without a job or
    // job item. Does not depend on GetJob/GetJobItem of the removed records:
    // folders are listed first, then compared with the current repository.
    internal static void Sweep()
    {
        if (!_installed) return;
        lock (SweepGate)
        {
            try
            {
                var manager = SyncManager();
                if (manager == null) return;
                Interlocked.Increment(ref _sweeps);
                foreach (var job in Jobs(manager))
                {
                    var id = Long(Get(job, "Id"));
                    var items = JobItems(manager, id);
                    if (SafePrivate(() => IsPrivateId(Long(Get(job, "ItemId"))) || IsPrivateId(Long(Get(job, "ParentId")))
                        || (Get(job, "RequestedItemIds") as long[] ?? Array.Empty<long>()).Any(IsPrivateId)))
                    {
                        manager.GetType().GetMethod("CancelJob", new[] { typeof(long), typeof(bool), typeof(CancellationToken) })!
                            .Invoke(manager, new object[] { id, true, CancellationToken.None });
                        Interlocked.Increment(ref _cancelledJobs);
                        continue;
                    }
                    foreach (var item in items.Where(item => SafePrivate(() => IsPrivateId(Long(Get(item, "ItemId"))))))
                    { CancelJobItem(item); Interlocked.Increment(ref _cancelledItems); }
                }
                RemoveOrphans(manager);
            }
            catch (Exception error) { Volatile.Write(ref _lastSweepError, "sweep:" + error.GetType().Name); }
        }
    }
    private static void RemoveOrphans(object manager)
    {
        var processor = manager.GetType().GetMethod("GetSyncJobProcessor", All)!.Invoke(manager, null)!;
        var roots = ((List<string>)processor.GetType().GetMethod("GetPossibleTemporaryPaths")!.Invoke(processor, new object[] { 0L })!)
            .Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        static bool Numeric(string name, out long id) => long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
        foreach (var root in roots.Where(Directory.Exists))
        {
            if (new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint)) { Interlocked.Increment(ref _orphansSkipped); continue; }
            var folders = Directory.GetDirectories(root);
            var jobs = Jobs(manager).Select(job => Long(Get(job, "Id"))).ToHashSet();
            foreach (var folder in folders)
            {
                if (!Numeric(Path.GetFileName(folder), out var jobId)) continue;
                if (!jobs.Contains(jobId)) { RemoveTree(root, folder); continue; }
                var children = Directory.GetDirectories(folder);
                var items = JobItems(manager, jobId).Select(item => Long(Get(item, "Id"))).ToHashSet();
                foreach (var child in children)
                    if (Numeric(Path.GetFileName(child), out var itemId) && !items.Contains(itemId)) RemoveTree(root, child);
            }
        }
    }
    // Removes one tree below root, refusing reparse points anywhere in it.
    private static void RemoveTree(string root, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var canonical = Path.GetFullPath(folder);
        if (!canonical.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison)) { Interlocked.Increment(ref _orphansSkipped); return; }
        var entries = new DirectoryInfo(canonical).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }).ToArray();
        if (new DirectoryInfo(canonical).Attributes.HasFlag(FileAttributes.ReparsePoint) || entries.Any(entry => entry.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        { Interlocked.Increment(ref _orphansSkipped); return; }
        try
        {
            foreach (var file in entries.OfType<FileInfo>()) file.Delete();
            foreach (var directory in entries.OfType<DirectoryInfo>().OrderByDescending(value => value.FullName.Length)) directory.Delete();
            Directory.Delete(canonical);
            Interlocked.Increment(ref _orphansRemoved);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Interlocked.Increment(ref _orphansSkipped); }
    }

    // ---- Live streams -------------------------------------------------------
    private static bool BeforeDynamicSources(BaseItem __0, ref Task<IEnumerable<MediaBrowser.Model.Dto.MediaSourceInfo>> __result)
    {
        if (__0 == null || !SafePrivate(() => IsPrivate(__0))) return true;
        Interlocked.Increment(ref _liveDenied);
        __result = Task.FromResult<IEnumerable<MediaBrowser.Model.Dto.MediaSourceInfo>>(Array.Empty<MediaBrowser.Model.Dto.MediaSourceInfo>());
        return false;
    }
    // Before a provider-opened stream becomes addressable by LiveStreamId.
    // Native OpenLiveStreamInternal2 closes the provider stream on failure.
    private static void BeforeOpenStream(MediaBrowser.Controller.Library.ILiveStream __1)
    {
        if (SafePrivate(() => IsPrivateSource(__1?.MediaSource))) { Interlocked.Increment(ref _liveDenied); throw Denied(); }
    }

    // ---- Outbound messages --------------------------------------------------
    private static readonly HashSet<string> NonItemFields = new(StringComparer.Ordinal) {
        "ServerId", "UserId", "DeviceId", "SessionId", "PlaySessionId", "ControllingUserId", "InternalDeviceId", "UserInternalId",
        "MessageId", "ConsumerId", "LiveStreamId", "TranscodingId", "AppId", "PartyId" };
    private static readonly HashSet<string> ItemArrays = new(StringComparer.Ordinal) {
        "ItemsAdded", "ItemsRemoved", "ItemsUpdated", "FoldersAddedTo", "FoldersRemovedFrom", "CollectionFolders" };
    private sealed class Decider
    {
        private readonly User? _user;
        private PersonalYouTubeNativeAccess.ListContext? _context;
        private PersonalYouTubePublicationJournal.Snapshot? _snapshot;
        private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);
        internal Decider(User? user) => _user = user == null || user.Policy.IsDisabled ? null : user;
        private PersonalYouTubePublicationJournal.Snapshot Journal() => _snapshot ??= new PersonalYouTubePublicationJournal(_directory!).ReadSnapshot();
        internal bool AnyPrivate() => Journal().PrivateNumbers.Length != 0 || Journal().PrivateGuids.Length != 0;
        internal bool Leaks(string token)
        {
            if (_known.TryGetValue(token, out var known)) return known;
            long? number = null; Guid? guid = null; BaseItem? item = null;
            if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            { if (id <= 0) return _known[token] = false; number = id; item = _library!.GetItemById(id); }
            else if (Guid.TryParse(token, out var value) && value != Guid.Empty) { guid = value; item = _library!.GetItemById(value); }
            else return _known[token] = false;
            bool leaks;
            if (item == null) leaks = Journal().ContainsAlias(number, guid);
            else if (PersonalYouTubeNativeAccess.ListContext.IsMetadata(item)) leaks = _access!.DecideItem(item, _user) == Access.Denied;
            else leaks = (_context ??= _access!.CreateListContext(_user, new Dictionary<long, BaseItem>())).DecideOrdinary(item) == Access.Denied;
            return _known[token] = leaks;
        }
    }
    private static bool ValueLeaks(JsonValue value, string? name, Decider decider)
    {
        if (name != null && NonItemFields.Contains(name)) return false;
        var idLike = name != null && (name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("Ids", StringComparison.Ordinal)
            || name.EndsWith("ID", StringComparison.Ordinal) || ItemArrays.Contains(name));
        if (value.TryGetValue<string>(out var text))
        {
            if (text.Length is 32 or 36 && Guid.TryParse(text, out _)) return decider.Leaks(text);
            if (!idLike) return false;
            return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(decider.Leaks);
        }
        if (idLike && value.TryGetValue<long>(out var number)) return decider.Leaks(number.ToString(CultureInfo.InvariantCulture));
        return false;
    }
    // Removes private references the recipient may not see. Returns true when
    // the node itself must go. A scalar item reference removes its whole
    // object; strict also removes an object when anything below it leaked.
    private static bool Prune(JsonNode? node, string? name, Decider decider, bool strict, ref bool changed)
    {
        switch (node)
        {
            case JsonValue value: return ValueLeaks(value, name, decider);
            case JsonArray array:
                for (var index = array.Count - 1; index >= 0; index--)
                    if (Prune(array[index], name, decider, strict, ref changed)) { array.RemoveAt(index); changed = true; }
                return false;
            case JsonObject value:
                foreach (var pair in value.ToArray())
                {
                    if (pair.Value is JsonValue scalar) { if (ValueLeaks(scalar, pair.Key, decider)) return true; continue; }
                    var before = pair.Value is JsonArray list ? list.Count : -1;
                    if (Prune(pair.Value, pair.Key, decider, strict, ref changed))
                    {
                        if (strict) return true;
                        value[pair.Key] = null; changed = true;
                    }
                    else if (pair.Key == "Items" && pair.Value is JsonArray items && before > items.Count
                        && value["TotalRecordCount"] is JsonValue total && total.TryGetValue<long>(out var count))
                        value["TotalRecordCount"] = Math.Max(0, count - (before - items.Count));
                }
                return false;
            default: return false;
        }
    }
    private static readonly System.Text.Json.JsonSerializerOptions Output = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    // Returns the text unchanged, a filtered message, or null to drop it.
    internal static string? FilterMessage(string text, User? user)
    {
        if (text.Length == 0 || text[0] != '{') return text;
        var decider = new Decider(user);
        if (!decider.AnyPrivate()) return text;
        JsonObject? root;
        try { root = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { root = null; }
        if (root == null) return null;
        var type = (root["MessageType"] as JsonValue)?.TryGetValue<string>(out var name) == true ? name : "";
        var changed = false;
        if (Prune(root, null, decider, type != "Sessions", ref changed)) return null;
        if (!changed) return text;
        if (type == "LibraryChanged" && root["Data"] is JsonObject data && data.All(pair => pair.Value is not JsonArray array || array.Count == 0)) return null;
        return root.ToJsonString(Output);
    }
    // Same filter for a native object: an unchanged instance, a filtered copy
    // of the same type, or null.
    internal static object? FilterObject(object value, User? user, bool lenient)
    {
        var decider = new Decider(user);
        if (!decider.AnyPrivate()) return value;
        var text = _json!.SerializeToString(value);
        JsonNode? root;
        try { root = JsonNode.Parse(text); } catch (JsonException) { return null; }
        var changed = false;
        if (Prune(root, null, decider, !lenient, ref changed)) return null;
        return changed ? _json.DeserializeFromString(root!.ToJsonString(Output), value.GetType()) : value;
    }
    private static bool BeforeSocketText(object __instance, ref ReadOnlyMemory<char> __0, ref Task __result)
    {
        try
        {
            var original = __0.ToString();
            var filtered = FilterMessage(original, __instance.GetType().GetProperty("User")!.GetValue(__instance) as User);
            if (filtered == null) { Interlocked.Increment(ref _messagesDropped); __result = Task.CompletedTask; return false; }
            if (!ReferenceEquals(filtered, original)) { Interlocked.Increment(ref _messagesFiltered); __0 = filtered.AsMemory(); }
            return true;
        }
        catch (Exception) { Interlocked.Increment(ref _messagesDropped); __result = Task.CompletedTask; return false; }
    }
    private static bool BeforeSessionMessage(MediaBrowser.Controller.Session.SessionInfo __0, string __2, ref object __3, ref Task __result)
    {
        if (__3 == null || __3 is string) return true;
        try
        {
            // WebSocket text is filtered per connection user above.
            if (__0.SessionControllers.All(controller => controller.GetType().FullName == "Emby.Server.Implementations.Session.WebSocketController")) return true;
            var user = __0.UserInternalId == 0 ? null : Plugin.ResolveService<IUserManager>()?.GetUserById(__0.UserInternalId);
            var filtered = FilterObject(__3, user, __2 == "Sessions");
            if (filtered == null) { Interlocked.Increment(ref _messagesDropped); __result = Task.CompletedTask; return false; }
            if (!ReferenceEquals(filtered, __3)) { Interlocked.Increment(ref _messagesFiltered); __3 = filtered; }
            return true;
        }
        catch (Exception) { Interlocked.Increment(ref _messagesDropped); __result = Task.CompletedTask; return false; }
    }
    private static bool BeforeNotification(object __2)
    {
        try
        {
            var privateEvent = Get(__2, "Item") is BaseItem item && IsPrivate(item)
                || Get(__2, "ItemDto") is BaseItemDto dto && IsPrivateReference(dto.Id)
                || Get(Get(__2, "Session"), "NowPlayingItem") is BaseItemDto playing && IsPrivateReference(playing.Id)
                || (Get(__2, "CollectionFolders") as BaseItem[] ?? Array.Empty<BaseItem>()).Any(IsPrivate);
            if (!privateEvent) return true;
        }
        catch (Exception) { }
        Interlocked.Increment(ref _notificationsDropped);
        return false;
    }
    private static bool BeforeActivity(MediaBrowser.Model.Activity.ActivityLogEntry __0)
    {
        if (__0 == null || string.IsNullOrEmpty(__0.ItemId) || !SafePrivate(() => IsPrivateReference(__0.ItemId))) return true;
        Interlocked.Increment(ref _notificationsDropped);
        return false;
    }

    // ---- DLNA ---------------------------------------------------------------
    private static void BeforeDlna(object __instance, out IDisposable? __state)
    {
        __state = null;
        var user = __instance.GetType().GetField("_user", All)!.GetValue(__instance) as User ?? throw Denied();
        __state = PersonalYouTubeItemListGate.EnterDeviceScope(user, CancellationToken.None);
        Interlocked.Increment(ref _dlnaScopes);
    }
    private static Exception? DlnaFinished(Exception? __exception, IDisposable? __state)
    { __state?.Dispose(); return __exception; }
    private static void AfterDlnaObject(object __result)
    {
        if (Get(__result, "Item") is BaseItem item && SafePrivate(() => IsPrivate(item))) throw Denied();
    }

    // ---- HTTP request boundary ------------------------------------------------
    private static readonly HashSet<string> SyncItemDtos = new(StringComparer.Ordinal) {
        "Emby.Server.Sync.Api.CreateSyncJob", "Emby.Server.Sync.Api.GetSyncDialogOptions", "Emby.Server.Sync.Api.GetSyncStatus",
        "Emby.Server.Sync.Api.CancelItems", "Emby.Server.Sync.Api.GetSyncJobs", "Emby.Server.Sync.Api.GetSyncJobItems",
        "Emby.Server.Sync.Api.UpdateSyncJob", "Emby.Server.Sync.Api.SyncData", "Emby.Server.Sync.Api.ReportOfflineActions",
        "Emby.Server.Sync.Api.GetReadySyncItems", "Emby.Server.Sync.Api.GetSyncTargets" };
    private static readonly HashSet<string> SyncJobDtos = new(StringComparer.Ordinal) { "Emby.Server.Sync.Api.GetSyncJob", "Emby.Server.Sync.Api.CancelSyncJob" };
    private static readonly HashSet<string> SyncJobItemDtos = new(StringComparer.Ordinal) {
        "Emby.Server.Sync.Api.EnableSyncJobItem", "Emby.Server.Sync.Api.MarkJobItemForRemoval", "Emby.Server.Sync.Api.UnmarkJobItemForRemoval",
        "Emby.Server.Sync.Api.CancelSyncJobItem", "Emby.Server.Sync.Api.ReportSyncJobItemTransferred",
        "Emby.Server.Sync.Api.GetSyncJobItemFile", "Emby.Server.Sync.Api.GetSyncJobItemAdditionalFile" };
    private static readonly HashSet<string> OtherDtos = new(StringComparer.Ordinal) {
        "Emby.Server.MediaEncoding.Api.OpenMediaSource", "Emby.Server.MediaEncoding.Api.GetLiveStreamMediaInfo", "Emby.Server.MediaEncoding.Api.CloseMediaSource",
        "Emby.Server.MediaEncoding.Api.ReportPlaybackStart", "Emby.Server.MediaEncoding.Api.ReportPlaybackProgress", "Emby.Server.MediaEncoding.Api.ReportPlaybackStopped",
        "Emby.Api.Session.Play", "Emby.Api.Session.DisplayContent", "Emby.Api.Session.GetSessions", "Emby.Api.Session.GetSessionPlayQueue",
        "Emby.ActivityLog.Api.GetActivityLogs", "Emby.Dlna.Api.ProcessContentDirectoryControlRequest" };
    // Results filtered for the requesting account before serialization.
    private static readonly HashSet<string> FilteredResults = new(StringComparer.Ordinal) {
        "Emby.Server.Sync.Api.GetSyncJobs", "Emby.Server.Sync.Api.GetSyncJobItems", "Emby.Server.Sync.Api.GetReadySyncItems",
        "Emby.Server.Sync.Api.SyncData", "Emby.Server.Sync.Api.GetSyncJob", "Emby.Server.Sync.Api.CreateSyncJob",
        "Emby.Api.Session.GetSessions", "Emby.Api.Session.GetSessionPlayQueue", "Emby.ActivityLog.Api.GetActivityLogs" };
    internal sealed record RequestContext(User? User, string Dto);
    internal static bool IsTarget(Type type) => type.FullName is string name
        && (SyncItemDtos.Contains(name) || SyncJobDtos.Contains(name) || SyncJobItemDtos.Contains(name) || OtherDtos.Contains(name));
    private static IEnumerable<string> Refs(object? value) => value switch
    {
        null => Array.Empty<string>(),
        string text => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        string[] texts => texts,
        long number => number > 0 ? new[] { number.ToString(CultureInfo.InvariantCulture) } : Array.Empty<string>(),
        long[] numbers => numbers.Where(number => number > 0).Select(number => number.ToString(CultureInfo.InvariantCulture)),
        _ => Array.Empty<string>()
    };
    private static void ClaimedSelf(object dto, User user)
    {
        var claim = Get(dto, "UserId")?.ToString();
        if (string.IsNullOrEmpty(claim) || claim == "0" || user.Policy.IsAdministrator) return;
        if (!Guid.TryParse(claim, out var claimed) || claimed != user.Id) throw Denied();
    }
    internal static bool BeforeExecute(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state = null;
        var name = dto.GetType().FullName!;
        try
        {
            if (!Installed()) throw Denied();
            var user = _authorization!.GetAuthorizationInfo(request).User;
            if (user?.Policy.IsDisabled == true) throw Denied();
            if (SyncItemDtos.Contains(name) || SyncJobDtos.Contains(name) || SyncJobItemDtos.Contains(name))
            {
                if (user == null) throw Denied();
                CheckSync(dto, name, user);
            }
            else CheckOther(dto, name, user);
            state = FilteredResults.Contains(name) ? new RequestContext(user, name) : null;
            return true;
        }
        catch (Exception)
        {
            if (name.StartsWith("Emby.Server.Sync.", StringComparison.Ordinal)) Interlocked.Increment(ref _syncDenied);
            else if (name.Contains("MediaSource", StringComparison.Ordinal) || name.Contains("LiveStream", StringComparison.Ordinal)) Interlocked.Increment(ref _liveDenied);
            else Interlocked.Increment(ref _sessionsDenied);
            result = Task.FromException<object>(Denied());
            return false;
        }
    }
    private static void CheckSync(object dto, string name, User user)
    {
        // Sync of private content is not supported, also for its owner.
        bool Private(string reference) => SafePrivate(() => IsPrivateReference(reference) || _access!.DecideReference(reference, user) == Access.Denied);
        if (name is "Emby.Server.Sync.Api.CreateSyncJob" or "Emby.Server.Sync.Api.GetSyncDialogOptions" or "Emby.Server.Sync.Api.GetSyncTargets"
            or "Emby.Server.Sync.Api.GetSyncJobs")
            ClaimedSelf(dto, user);
        var manager = SyncManager() ?? throw Denied();
        if (SyncItemDtos.Contains(name))
        {
            foreach (var field in new[] { "ItemIds", "ItemId", "ParentId", "RequestedItemIds" })
                if (Refs(Get(dto, field)).Any(Private)) throw Denied();
            if (name == "Emby.Server.Sync.Api.UpdateSyncJob" || name == "Emby.Server.Sync.Api.GetSyncJobItems" && Long(Get(dto, "JobId")) > 0)
            {
                var jobId = Long(name == "Emby.Server.Sync.Api.UpdateSyncJob" ? Get(dto, "Id") : Get(dto, "JobId"));
                var job = manager.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!.Invoke(manager, new object[] { jobId, CancellationToken.None });
                if (job != null && SafePrivate(() => JobPrivate(job, JobItems(manager, jobId)))) throw Denied();
            }
            if (name == "Emby.Server.Sync.Api.SyncData" && Get(dto, "LocalItemIds") is string[] local)
                dto.GetType().GetProperty("LocalItemIds")!.SetValue(dto, local.Where(reference => !Private(reference)).ToArray());
            if (name == "Emby.Server.Sync.Api.ReportOfflineActions" && dto is System.Collections.IList actions)
                for (var index = actions.Count - 1; index >= 0; index--)
                    if (Private(Get(actions[index], "ItemId")?.ToString() ?? "")) actions.RemoveAt(index);
            return;
        }
        var id = Long(Get(dto, "Id"));
        if (id <= 0) throw Denied();
        if (SyncJobDtos.Contains(name))
        {
            var job = manager.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!.Invoke(manager, new object[] { id, CancellationToken.None });
            if (job != null && SafePrivate(() => JobPrivate(job, JobItems(manager, id)))) throw Denied();
            return;
        }
        var jobItem = manager.GetType().GetMethod("GetJobItem", new[] { typeof(long), typeof(CancellationToken) })!.Invoke(manager, new object[] { id, CancellationToken.None });
        if (jobItem == null) throw Denied();
        var parent = manager.GetType().GetMethod("GetJob", new[] { typeof(long), typeof(CancellationToken) })!.Invoke(manager, new object[] { Long(Get(jobItem, "JobId")), CancellationToken.None });
        if (SafePrivate(() => IsPrivateId(Long(Get(jobItem, "ItemId"))) || parent != null && JobPrivate(parent, Array.Empty<object>()))) throw Denied();
    }
    private static void CheckOther(object dto, string name, User? user)
    {
        bool Denies(string reference) => SafePrivate(() => _access!.DecideReference(reference, user) == Access.Denied);
        switch (name)
        {
            case "Emby.Server.MediaEncoding.Api.OpenMediaSource":
                // Live streams of private content are not supported.
                if (SafePrivate(() => IsPrivateId(Long(Get(dto, "ItemId"))))) throw Denied();
                break;
            case "Emby.Server.MediaEncoding.Api.GetLiveStreamMediaInfo":
            case "Emby.Server.MediaEncoding.Api.CloseMediaSource":
                var live = Get(dto, "LiveStreamId") as string;
                if (!string.IsNullOrEmpty(live))
                {
                    var sources = Plugin.ResolveService<IMediaSourceManager>() ?? throw Denied();
                    if (SafePrivate(() => IsPrivateSource(sources.GetLiveStreamMediaSource(live)))) throw Denied();
                }
                break;
            case "Emby.Server.MediaEncoding.Api.ReportPlaybackStart":
            case "Emby.Server.MediaEncoding.Api.ReportPlaybackProgress":
            case "Emby.Server.MediaEncoding.Api.ReportPlaybackStopped":
                if (Refs(Get(dto, "ItemId")).Any(Denies)) throw Denied();
                if (Get(dto, "NowPlayingQueue") is Array queue && queue.Cast<object>().Any(entry => Refs(Get(entry, "Id")?.ToString()).Any(Denies))) throw Denied();
                break;
            case "Emby.Api.Session.Play":
                if (Refs(Get(dto, "ItemIds")).Any(Denies)) throw Denied();
                break;
            case "Emby.Api.Session.DisplayContent":
                if (Refs(Get(dto, "ItemId")).Any(Denies)) throw Denied();
                break;
            case "Emby.Dlna.Api.ProcessContentDirectoryControlRequest":
                if (!_dlnaInstalled) throw Denied();
                break;
        }
    }
    internal static Task<object> AfterExecute(Task<object> task, RequestContext context) => Finish(task, context);
    private static async Task<object> Finish(Task<object> task, RequestContext context)
    {
        var result = await task.ConfigureAwait(false);
        if (result == null || result is string || result is Stream || result.GetType().Namespace?.StartsWith("Emby.Server.Implementations", StringComparison.Ordinal) == true)
            return result!;
        try { return FilterObject(result, context.User, context.Dto == "Emby.Api.Session.GetSessions") ?? throw Denied(); }
        catch (Exception) { throw Denied(); }
    }
}
