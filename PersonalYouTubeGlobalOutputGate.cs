using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Server-wide sinks never inherit the configured DLNA user or an event owner.
// Installed through the isolated fixture until native positive controls pass.
internal static class PersonalYouTubeGlobalOutputGate
{
    private const string Owner = "emby.youtubeplugin.personal-global-output";
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static PersonalYouTubeNativeAccess? _access;
    private static IJsonSerializer? _json;
    private static PersonalYouTubeNativeBindings? _bindings;
    private static IAuthorizationContext? _authorization;
    private static IHttpResultFactory? _results;
    private static string? _directory;
    private static IUserManager? _users;
    private sealed record ActivityProof(string Authority, long SourceVersion);
    private static readonly ConditionalWeakTable<QueryResult<ActivityLogEntry>, ActivityProof> ActivityProofs = new();
    private static readonly Guid ActivityWriterOwner = new("2ca372c9-e216-45cf-a9bb-fa4c857c4988");
    [ThreadStatic] private static int _activityRead;
    private static Type? _harmony;
    private static readonly List<(MethodInfo Native, MethodInfo Callback, string Kind)> Hooks = new();
    private static bool _installed, _dlna;
    private static string _error = "NotInitialized";
    private static long _notifications, _activities, _dlnaRequests, _queueChecks, _queueDrops;
    private static string _lastFailure = "";
    internal sealed record State(bool Installed, string Error, bool DlnaInstalled, long NotificationsDropped, long ActivitiesDropped, long DlnaRequests, string LastFailure, long QueueChecks, long QueueDrops);
    internal static State Snapshot()
    {
        try
        {
            var ready = _installed && Hooks.All(hook => {
                var info = _harmony!.GetMethod("GetPatchInfo")!.Invoke(null, new object[] { hook.Native });
                return info?.GetType().GetField(hook.Kind)!.GetValue(info) is System.Collections.IEnumerable entries
                    && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry) == hook.Callback);
            });
            return new(ready, ready ? "" : _error, ready && _dlna, _notifications, _activities, _dlnaRequests, Volatile.Read(ref _lastFailure), _queueChecks, _queueDrops);
        }
        catch { return new(false, "PatchLost", false, _notifications, _activities, _dlnaRequests, Volatile.Read(ref _lastFailure), _queueChecks, _queueDrops); }
    }
    private static object? Get(object? value, string name) => value?.GetType().GetProperty(name, All)?.GetValue(value);
    private static ResourceNotFoundException Missing() => new("Item not found.");
    internal static void Install(ILibraryManager library, string directory)
    {
        if (_installed) return;
        try
        {
            _access = new(directory, library);
            _bindings = new(directory);
            _directory = directory;
            _users = Plugin.ResolveService<IUserManager>() ?? throw Missing();
            _authorization = Plugin.ResolveService<IAuthorizationContext>() ?? throw Missing();
            _results = Plugin.ResolveService<IHttpResultFactory>() ?? throw Missing();
            _json = Plugin.ResolveService<IJsonSerializer>() ?? throw Missing();
            var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
            _harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var instance = Activator.CreateInstance(_harmony, Owner)!;
            Type Native(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).Single(t => t != null)!;
            void Hook(MethodInfo native, string hash, string callback, string kind)
            {
                if (Convert.ToHexString(SHA256.HashData(native.GetMethodBody()!.GetILAsByteArray()!)) != hash) throw Missing();
                var method = typeof(PersonalYouTubeGlobalOutputGate).GetMethod(callback, All)!;
                var patch = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!, method)!;
                var args = new object?[] { native, null, null, null, null };
                args[kind == "Prefixes" ? 1 : kind == "Postfixes" ? 2 : 4] = patch;
                _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5).Invoke(instance, args);
                Hooks.Add((native, method, kind));
            }
            var notifications = Native("Emby.Notifications.NotificationManager");
            Hook(notifications.GetMethods(All).Single(m => m.Name == "SendNotification" && m.GetParameters().Length == 4),
                "5763DC4EAE3D907200CA058E8011A1633BC0018814706DDF0C4BA3F56FCB2B40", nameof(BeforeNotification), "Prefixes");
            Hook(Native("Emby.ActivityLog.ActivityManager").GetMethods(All).Single(m => m.Name == "Create" && m.GetParameters().Length == 1),
                "C856DE43014223B3AA1279B69C6516F8C051DBCAFDB4ACCF34AAA414FD792255", nameof(BeforeActivity), "Prefixes");
            Hook(Native("Emby.ActivityLog.ActivityManager").GetMethods(All).Single(m => m.Name == "GetActivityLogEntries" && m.GetParameters().Length == 6),
                "88C3DCC04A44012727B4CF0065CB457CA3F88EA84D916082C5FEDC7C78231F34", nameof(BeforeActivityQuery), "Prefixes");
            Hook(Native("Emby.ActivityLog.Api.ActivityLogService").GetMethods(All).Single(m => m.Name == "Get" && m.GetParameters().Length == 1),
                "81D354023AE0664C50BCA6A76F63F9A2126951AC98AE45056043CDFEDD5AB20D", nameof(AfterActivityResponse), "Postfixes");
            // Check the queued snapshot again immediately before the concrete
            // notifier callback. No native notifier object is replaced.
            var adapterAssembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "PersonalYouTubeEventAdapter");
            if (adapterAssembly == null)
            {
                using var resource = typeof(PersonalYouTubeGlobalOutputGate).Assembly.GetManifestResourceStream("Emby.YouTubePlugin.Embedded.PersonalYouTubeEventAdapter.dll")!;
                adapterAssembly = AssemblyLoadContext.Default.LoadFromStream(resource);
            }
            var adapter = adapterAssembly.GetType("Emby.YouTubePlugin.RuntimeAdapters.EventAdapter", true)!;
            adapter.GetField("GlobalRedirect")!.SetValue(null, (Func<MethodInfo, MethodInfo?>)RedirectNotification);
            var queue = Native("Emby.Notifications.NotificationQueueManager").GetNestedTypes(All).Single(type => type.Name.StartsWith("<StartProcessingQueue>", StringComparison.Ordinal));
            var move = queue.GetMethod("MoveNext", All)!;
            if (Convert.ToHexString(SHA256.HashData(move.GetMethodBody()!.GetILAsByteArray()!))
                != "81C4EDF75A65C0B48E439B7A1E68EC7684E98E74C48A9E9770A204E56BB6C4C6") throw Missing();
            var transpiler = adapter.GetMethod("Transpile")!;
            var queuePatch = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!, transpiler)!;
            _harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(instance, new object?[] { move, null, null, queuePatch, null });
            Hooks.Add((move, transpiler, "Transpilers"));
            var dlna = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Dlna.ContentDirectory.ControlHandler")).SingleOrDefault(t => t != null);
            if (dlna != null)
            {
                var result = dlna.GetMethods(All).Single(m => m.Name == "GetResult" && m.GetParameters().Length == 3);
                const string resultHash = "133F8AF08A3D9FD30997BD70613B3C76B10948572897F96673D51B8AD9956B7C";
                Hook(result, resultHash, nameof(BeforeDlna), "Prefixes");
                Hook(result, resultHash, nameof(AfterDlna), "Postfixes");
                Hook(result, resultHash, nameof(DlnaFailed), "Finalizers");
                Hook(dlna.GetMethods(All).Single(m => m.Name == "GetItemFromObjectId" && m.GetParameters().Length == 2),
                    "A32FFBBA448F3DAE7B071F6AFD03DDD4FBC5240CE52B1BD5452B48F2BB6572E1", nameof(AfterDlnaObject), "Postfixes");
                _dlna = true;
            }
            _installed = true; _error = "PatchLost";
        }
        catch (Exception error) { _error = "UnsupportedGlobalContract:" + error.GetBaseException().GetType().Name; }
    }
    private static MethodInfo? RedirectNotification(MethodInfo target)
        => target.DeclaringType?.FullName == "Emby.Notifications.INotifier" && target.Name == "SendNotification"
            && target.ReturnType == typeof(Task) && target.GetParameters().Length == 2
            ? typeof(PersonalYouTubeGlobalOutputGate).GetMethod(nameof(DeliverNotification), All) : null;
    private static Task DeliverNotification(object notifier, object request, CancellationToken cancellationToken)
    {
        try
        {
            Interlocked.Increment(ref _queueChecks);
            if (!Snapshot().Installed) throw Missing();
            var json = _json!.SerializeToString(request);
            var filtered = PersonalYouTubeOutboundPayload.Filter("GlobalNotification", json,
                reference => _access!.DecideReference(reference, null) == Access.Denied);
            if (filtered.Drop || filtered.Changed || PrivateMarkers(json)) { Interlocked.Increment(ref _queueDrops); return Task.CompletedTask; }
            var contract = notifier.GetType().GetInterfaces().Single(type => type.FullName == "Emby.Notifications.INotifier");
            return (Task)contract.GetMethod("SendNotification")!.Invoke(notifier, new[] { request, (object)cancellationToken })!;
        }
        catch (Exception error)
        { Volatile.Write(ref _lastFailure, "Queue:" + error.GetBaseException().GetType().Name); Interlocked.Increment(ref _queueDrops); return Task.CompletedTask; }
    }
    private static bool Private(BaseItem item) => _access!.DecideItem(item, null) == Access.Denied;
    private static bool Private(BaseItemDto item) => _access!.DecideReference(item.Id, null) == Access.Denied;
    private static bool BeforeNotification(object __2)
    {
        try
        {
            if (!Snapshot().Installed) return false;
            var secret = Get(__2, "Item") is BaseItem item && Private(item)
                || Get(__2, "ItemDto") is BaseItemDto dto && Private(dto)
                || Get(Get(__2, "Session"), "NowPlayingItem") is BaseItemDto playing && Private(playing)
                || (Get(__2, "CollectionFolders") as BaseItem[] ?? Array.Empty<BaseItem>()).Any(Private)
                || PrivateMarkers(string.Join("\n", new[] { Get(__2, "Title") as string, Get(__2, "Description") as string, Get(__2, "Url") as string }));
            if (!secret) return true;
        }
        catch { }
        Interlocked.Increment(ref _notifications); return false;
    }
    private static bool BeforeActivity(ActivityLogEntry __0)
    {
        try
        {
            if (!Snapshot().Installed) return false;
            if (!PrivateActivity(__0)) return true;
        }
        catch { }
        Interlocked.Increment(ref _activities); return false;
    }
    private static bool PrivateActivity(ActivityLogEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.ItemId) && _access!.DecideReference(entry.ItemId, null) == Access.Denied) return true;
        // Native folder activity may have no ItemId but include a generation
        // or collection GUID in its title/path. Preserve that classification
        // after native source removal using the durable binding history.
        var text = string.Join("\n", new[] { entry.Name, entry.Overview, entry.ShortOverview });
        return PrivateMarkers(text);
    }
    private static void AfterActivityResponse(object __instance, ref object __result)
    {
        var request = (IRequest)Get(__instance, "Request")!;
        var phase = "contract";
        try
        {
            if (!Snapshot().Installed || __result is not QueryResult<ActivityLogEntry> native) throw Missing();
            var auth = _authorization!.GetAuthorizationInfo(request);
            var userNumber = auth.User?.InternalId ?? 0;
            var userId = auth.User?.Id;
            var token = auth.Token;
            phase = "proof";
            if (!ActivityProofs.TryGetValue(native, out var proof)) throw Missing();
            // Freeze the rows before native serialization. Neither a cached
            // ActivityLogEntry nor its array can change the guarded payload.
            phase = "freeze";
            var snapshot = _json!.DeserializeFromString<QueryResult<ActivityLogEntry>>(_json.SerializeToString(native));
            bool Allowed() => Snapshot().Installed
                && (userNumber > 0 ? PersonalYouTubeItemListGate.UserTokenActive(token, userNumber)
                    && _users!.GetUserById(userNumber) is { Policy.IsDisabled: false } current && current.Id == userId
                    : PersonalYouTubeItemListGate.ServerTokenActive(token))
                && proof.Authority == PersonalYouTubeSourceAuthorityStamp.Read(_directory!, null)
                && PersonalYouTubeNativeSourceBarrier.IsCurrent(proof.SourceVersion)
                && snapshot.Items.All(entry => !PrivateActivity(entry));
            phase = "authorization";
            if (!Allowed()) throw Missing();
            phase = "serialization";
            var result = _results!.GetResult(request, snapshot, new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
            phase = "writer";
            PersonalYouTubeItemListGate.RegisterWriter(result, ActivityWriterOwner, Allowed);
            __result = result;
        }
        catch (Exception error)
        {
            Volatile.Write(ref _lastFailure, "ActivityResponse:" + phase + ":" + error.GetBaseException().GetType().Name);
            PersonalYouTubeItemListGate.DiscardPrivateResult(__result, request.Response);
            throw Missing();
        }
    }
    private static bool PrivateMarkers(string text)
    {
        var markers = _bindings!.ReadAccessSnapshot(Guid.Empty).Items
            .SelectMany(binding => new[] { binding.GenerationId, binding.CollectionId, binding.ItemId }).ToHashSet();
        return System.Text.RegularExpressions.Regex.Matches(text, @"(?i)(?<![0-9a-f])(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})(?![0-9a-f])")
            .Any(match => Guid.TryParse(match.Value, out var id) && markers.Contains(id));
    }
    private static bool BeforeActivityQuery(object __instance, MethodBase __originalMethod,
        DateTimeOffset? __0, bool? __1, int? __2, int? __3, bool __4, CancellationToken __5,
        ref QueryResult<ActivityLogEntry> __result)
    {
        if (_activityRead > 0) return true;
        try
        {
            if (!Snapshot().Installed) throw Missing();
            __5.ThrowIfCancellationRequested();
            var proof = new ActivityProof(PersonalYouTubeSourceAuthorityStamp.Read(_directory!, null), PersonalYouTubeNativeSourceBarrier.Snapshot().Version);
            QueryResult<ActivityLogEntry> native;
            _activityRead++;
            try { native = (QueryResult<ActivityLogEntry>)__originalMethod.Invoke(__instance, new object?[] { __0, __1, null, null, false, __5 })!; }
            finally { _activityRead--; }
            var visible = native.Items.Where(entry => !PrivateActivity(entry)).ToArray();
            if (proof.Authority != PersonalYouTubeSourceAuthorityStamp.Read(_directory!, null)
                || !PersonalYouTubeNativeSourceBarrier.IsCurrent(proof.SourceVersion)) throw Missing();
            __5.ThrowIfCancellationRequested();
            var page = visible.Skip(Math.Max(0, __2 ?? 0));
            if (__3.HasValue) page = page.Take(Math.Max(0, __3.Value));
            __result = new QueryResult<ActivityLogEntry> { Items = page.ToArray(), TotalRecordCount = __4 ? visible.Length : 0 };
            ActivityProofs.Add(__result, proof);
            return false;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            Volatile.Write(ref _lastFailure, "ActivityQuery:" + error.GetBaseException().GetType().Name);
            __result = new QueryResult<ActivityLogEntry> { Items = Array.Empty<ActivityLogEntry>(), TotalRecordCount = 0 };
            return false;
        }
    }
    private static void BeforeDlna(out PersonalYouTubeItemListGate.DeviceRead? __state)
    {
        __state = null;
        if (!Snapshot().DlnaInstalled) throw Missing();
        __state = PersonalYouTubeItemListGate.EnterDeviceScope(CancellationToken.None);
        Interlocked.Increment(ref _dlnaRequests);
    }
    private static void AfterDlna(ref IEnumerable<KeyValuePair<string, string>> __result, PersonalYouTubeItemListGate.DeviceRead? __state)
    { try { __result = __result.ToArray(); __state?.RequireCurrent(true); } catch(Exception error) { Volatile.Write(ref _lastFailure, "Result:" + error.GetType().Name); throw; } finally { __state?.Dispose(); } }
    private static Exception? DlnaFailed(Exception? __exception, PersonalYouTubeItemListGate.DeviceRead? __state)
    { if(__exception != null) Volatile.Write(ref _lastFailure, "Native:" + __exception.GetType().Name + ":" + PersonalYouTubeItemListGate.DeviceFailure); __state?.Dispose(); return __exception; }
    private static void AfterDlnaObject(object __result)
    {
        if (Get(__result, "Item") is BaseItem item && PersonalYouTubeItemListGate.DeviceItemDenied(item))
        { Volatile.Write(ref PersonalYouTubeItemListGate.DeviceFailure, "Object:" + item.GetType().Name); throw Missing(); }
    }
}
