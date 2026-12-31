using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Request and immutable HTTP snapshot boundary. Installed independently in the
// isolated fixture until the full session/consumer race matrix is verified.
internal static class PersonalYouTubeSessionGate
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const string Owner = "emby.youtubeplugin.personal-sessions";
    private static readonly Guid ServerOwner = new("cf1d4994-2c5f-4637-a016-3e940db952da");
    private static readonly HashSet<string> SessionDtos = new(StringComparer.Ordinal) {
        "GetSessions", "GetSessionPlayQueue", "Play", "DisplayContent", "SendPlaystateCommand", "SendSystemCommand",
        "SendMessageCommand", "SendGeneralCommand", "SendFullGeneralCommand", "AddUserToSession", "RemoveUserFromSession" };
    private static readonly HashSet<string> ReportDtos = new(StringComparer.Ordinal) {
        "ReportPlaybackStart", "ReportPlaybackProgress", "ReportPlaybackStopped", "OnPlaybackStart", "OnPlaybackProgress", "OnPlaybackStopped" };
    private static readonly AsyncLocal<Context?> Current = new();
    private static ISessionManager? _sessions;
    private static ISessionContext? _sessionContext;
    private static IUserManager? _users;
    private static IAuthorizationContext? _authorization;
    private static IHttpResultFactory? _results;
    private static IJsonSerializer? _json;
    private static PersonalYouTubeNativeAccess? _access;
    private static PersonalYouTubeNativeBindings? _bindings;
    private static Type? _harmony;
    private static readonly List<(MethodInfo Native, MethodInfo Callback, string Kind)> Hooks = new();
    private static bool _installed;
    private static string _error = "NotInitialized";
    private static long _checked, _denied, _snapshots, _retiredStops;
    private static string _lastFailure = "";
    internal sealed record State(bool Installed, string Error, long Checked, long Denied, long Snapshots, string LastFailure, long RetiredStopWritesSkipped);
    internal static State Snapshot()
    {
        try
        {
            var installed = _installed && Hooks.Count == 3 && Hooks.All(hook => {
                var info = _harmony!.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object[] { hook.Native });
                return info?.GetType().GetField(hook.Kind)!.GetValue(info) is System.Collections.IEnumerable entries
                    && entries.Cast<object>().Any(entry => (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                        && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry) == hook.Callback);
            });
            return new(installed, installed ? "" : _error, _checked, _denied, _snapshots, Volatile.Read(ref _lastFailure), Interlocked.Read(ref _retiredStops));
        }
        catch { return new(false, "PatchVerificationFailed", _checked, _denied, _snapshots, Volatile.Read(ref _lastFailure), Interlocked.Read(ref _retiredStops)); }
    }
    private static object? Get(object? value, string property) => value?.GetType().GetProperty(property, All)?.GetValue(value);
    private static ResourceNotFoundException Missing() => new("Session not found.");
    internal static bool IsTarget(Type type) => type.Namespace == "Emby.Api.Session" && SessionDtos.Contains(type.Name)
        || type.Namespace == "Emby.Server.MediaEncoding.Api" && ReportDtos.Contains(type.Name);
    internal static void Install(ILibraryManager library, IAuthorizationContext authorization, string directory, IHttpResultFactory results)
    {
        if (_installed) return;
        try
        {
            _sessions = Plugin.ResolveService<ISessionManager>() ?? throw Missing();
            _sessionContext = Plugin.ResolveService<ISessionContext>() ?? throw Missing();
            _users = Plugin.ResolveService<IUserManager>() ?? throw Missing();
            _json = Plugin.ResolveService<IJsonSerializer>() ?? throw Missing();
            _authorization = authorization; _results = results; _access = new(directory, library); _bindings = new(directory);
            var adapterAssembly = EmbeddedDependencyLoader.LoadEventAdapter();
            var adapter = adapterAssembly.GetType("Emby.YouTubePlugin.RuntimeAdapters.EventAdapter", true)!;
            adapter.GetField("SessionRedirect")!.SetValue(null, (Func<MethodInfo, MethodInfo?>)Redirect);
            var callback = adapter.GetMethod("Transpile")!;
            var harmonyAssembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
            _harmony = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
            var harmony = Activator.CreateInstance(_harmony, Owner)!;
            var service = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Api.Session.SessionsService")).Single(t => t != null)!;
            var contracts = new Dictionary<string, string> {
                ["GetSessions"] = "8EDEEBBA72EC72902925A566869B28D68E406997ED9F6E7B36D85F0FF381AA1C",
                ["GetSessionPlayQueue"] = "A3BEEBB1F75F0199E88E09D1E37BF94191D8AD726C79F192F19E40C156BECE5C" };
            foreach (var contract in contracts)
            {
                var method = service.GetMethods(All).Single(m => m.Name == "Get" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == contract.Key);
                if (PersonalYouTubeNativeContractHash.Canonical(method) != contract.Value) throw Missing();
                var patch = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!, callback)!;
                _harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(harmony, new object?[] { method, null, null, patch, null });
                Hooks.Add((method, callback, "Transpilers"));
            }
            var stop = _sessions.GetType().GetMethods(All).Single(method => method.Name == "OnPlaybackStopped" && method.ReturnType == typeof(bool));
            if (PersonalYouTubeNativeContractHash.Canonical(stop)
                != "462F0E232B72E29D7A3A024B445AD7D54A489B6042D6AC9726CFF01862B58B5A") throw Missing();
            var stopCallback = typeof(PersonalYouTubeSessionGate).GetMethod(nameof(BeforeStoppedUserData), All)!;
            var stopPatch = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!, stopCallback)!;
            _harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(harmony, new object?[] { stop, stopPatch, null, null, null });
            Hooks.Add((stop, stopCallback, "Prefixes"));
            _installed = true; _error = "PatchLost";
        }
        catch (Exception error) { _error = "UnsupportedSessionContract:" + error.GetBaseException().GetType().Name; }
    }
    private static MethodInfo? Redirect(MethodInfo target)
    {
        if (target.DeclaringType?.FullName != "MediaBrowser.Controller.Api.BaseApiService" || target.Name != "ToOptimizedResult" || !target.IsGenericMethod) return null;
        var type = target.GetGenericArguments().Single();
        return type == typeof(SessionInfo[]) ? typeof(PersonalYouTubeSessionGate).GetMethod(nameof(SessionSnapshot), All)
            : type == typeof(QueryResult<BaseItemDto>) ? typeof(PersonalYouTubeSessionGate).GetMethod(nameof(QueueSnapshot), All) : null;
    }
    internal sealed class Context
    {
        internal readonly IRequest Request;
        internal readonly Guid? UserId;
        internal readonly long UserInternalId;
        internal readonly string Token;
        internal readonly Context? Previous;
        internal readonly bool Cleanup;
        internal readonly bool Metadata;
        internal readonly HashSet<string> Sources = new(StringComparer.Ordinal);
        internal readonly HashSet<SessionInfo> VisibleSessions = new();
        internal SessionInfo? Target;
        internal string? PersonalStart;
        internal (string Item, YouTubeHistory.Sample Sample)? HistorySample;
        internal Context(IRequest request, User? user, string token, bool cleanup, bool metadata)
        { Request = request; UserId = user?.Id; UserInternalId = user?.InternalId ?? 0; Token = token;
          Cleanup = cleanup; Metadata = metadata; Previous = Current.Value; }
        internal User? CurrentUser()
        {
            var current = UserId == null ? null : _users!.GetUserById(UserInternalId);
            return current != null && current.Id == UserId && current.InternalId == UserInternalId ? current : null;
        }
        internal bool Authenticated() => UserId == null ? PersonalYouTubeItemListGate.ServerTokenActive(Token)
            : CurrentUser() is { Policy.IsDisabled: false } && PersonalYouTubeItemListGate.UserTokenActive(Token, UserInternalId);
        internal bool Allowed() => Snapshot().Installed && PersonalYouTubeServiceReferenceGate.Snapshot().Installed && Authenticated()
            && Sources.All(source => AllowedReference(source, CurrentUser(), Cleanup))
            && VisibleSessions.All(session => _sessions!.Sessions.Any(current => ReferenceEquals(current, session)) && AllowTarget(session, CurrentUser(), false))
            && (Target == null || _sessions!.Sessions.Any(session => ReferenceEquals(session, Target)) && AllowTarget(Target, CurrentUser(), Cleanup));
    }
    internal static Func<bool>? SenderGuard() => Current.Value is { Metadata: false } context ? context.Allowed : null;
    private static IEnumerable<string> References(object? value) => value switch {
        null => Array.Empty<string>(), string text => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        long number when number > 0 => new[] { number.ToString(CultureInfo.InvariantCulture) },
        System.Collections.IEnumerable values => values.Cast<object>().SelectMany(References), _ => Array.Empty<string>() };
    private static string[] SessionReferences(SessionInfo session) => References(session.NowPlayingItem?.Id)
        .Concat(References(session.FullNowPlayingItem?.InternalId))
        .Concat((session.NowPlayingQueue ?? Array.Empty<MediaBrowser.Model.Session.QueueItem>()).SelectMany(item => References(item.Id))).Distinct().ToArray();
    private static bool AllowedReference(string source, User? user, bool cleanup = false)
    {
        var decision = _access!.DecideReference(source, user);
        return decision == Access.Unknown || decision == Access.Allowed && user != null
            || cleanup && user != null && _bindings!.Find(source.Replace("-", ""))?.OwnerUserId == user.Id;
    }
    private static bool AllowTarget(SessionInfo session, User? user, bool cleanup)
    {
        var refs = SessionReferences(session);
        if (!refs.All(source => AllowedReference(source, user, cleanup))) return false;
        var privateSession = refs.Any(source => _access!.DecideReference(source, null) != Access.Unknown);
        return !privateSession || user != null && session.UserInternalId == user.InternalId
            && (cleanup || session.AdditionalUsers == null || session.AdditionalUsers.Length == 0);
    }
    internal static bool BeforeExecute(object dto, IRequest request, ref Task<object> result, out object? state)
    {
        state = null; Interlocked.Increment(ref _checked);
        try
        {
            if (!Snapshot().Installed || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed) throw Missing();
            var auth = _authorization!.GetAuthorizationInfo(request);
            var cleanup = dto.GetType().Name is "ReportPlaybackStopped" or "OnPlaybackStopped" or "RemoveUserFromSession"
                || dto.GetType().Name == "SendPlaystateCommand" && Get(dto, "Command")?.ToString() == "Stop";
            var context = new Context(request, auth.User, auth.Token, cleanup,
                dto.GetType().Name is "GetSessions" or "GetSessionPlayQueue");
            if (!context.Authenticated()) throw Missing();
            var user = context.CurrentUser();
            if (dto.GetType().Name != "GetSessions")
            {
                var report = ReportDtos.Contains(dto.GetType().Name);
                var targetId = Get(dto, report ? "SessionId" : "Id") as string;
                var device = Get(dto, "DeviceId") as string;
                var targets = report ? new[] { _sessionContext!.GetSession(request) } : _sessions!.Sessions.Where(session => !string.IsNullOrEmpty(targetId) ? session.Id == targetId
                    : !string.IsNullOrEmpty(device) && session.DeviceId == device).ToArray();
                if (targets.Length != 1) throw Missing();
                context.Target = targets[0];
                if (report && (user == null || context.Target.UserInternalId != user.InternalId
                    || !string.IsNullOrEmpty(targetId) && context.Target.Id != targetId)) throw Missing();
                if (!AllowTarget(context.Target, user, cleanup)) throw Missing();
                var explicitSources = References(Get(dto, "ItemId")).Concat(References(Get(dto, "ItemIds")))
                    .Concat(References(Get(dto, "MediaSourceId")))
                    .Concat((Get(dto, "NowPlayingQueue") as Array)?.Cast<object>().SelectMany(item => References(Get(item, "Id"))) ?? Array.Empty<string>()).ToArray();
                var nestedSources = new HashSet<string>(StringComparer.Ordinal);
                var inspected = PersonalYouTubeOutboundPayload.Filter("SessionCommand", _json!.SerializeToString(dto), source => {
                    var allowed = AllowedReference(source, user, cleanup);
                    if (allowed && _access!.DecideReference(source, null) != Access.Unknown) nestedSources.Add(source);
                    return !allowed;
                });
                if (inspected.Drop || inspected.Changed) throw Missing();
                var sources = explicitSources.Concat(nestedSources).Distinct().ToArray();
                if (!sources.All(source => AllowedReference(source, user, cleanup))) throw Missing();
                if (sources.Any(source => _access!.DecideReference(source, null) != Access.Unknown)
                    && (user == null || context.Target.UserInternalId != user.InternalId || !cleanup && context.Target.AdditionalUsers?.Length > 0)) throw Missing();
                context.Sources.UnionWith(sources);
                if (cleanup) context.Sources.UnionWith(SessionReferences(context.Target));
                var claim = Get(dto, "ControllingUserId") as string;
                if (!string.IsNullOrEmpty(claim) && (user == null || !Guid.TryParse(claim, out var id) || id != user.Id)) throw Missing();
                if (dto.GetType().Name == "AddUserToSession" && SessionReferences(context.Target).Any(source => _access!.DecideReference(source, null) != Access.Unknown)
                    && (!Guid.TryParse(Get(dto, "UserId") as string, out var added) || added != user?.Id)) throw Missing();
                if (dto.GetType().Name is "ReportPlaybackStart" or "OnPlaybackStart"
                    && Get(dto, "ItemId") is string video && PersonalYouTubeRemote.Virtual(video))
                    context.PersonalStart = video;
                if (report && user != null && context.Target.AdditionalUsers?.Length is not > 0
                    && Get(dto, "ItemId") is string itemId && PersonalYouTubeRemote.Virtual(itemId)
                    && Get(dto, "PlaySessionId") is string playId)
                {
                    var kind = context.PersonalStart != null ? YouTubeHistory.Event.Start
                        : cleanup ? YouTubeHistory.Event.Stop : YouTubeHistory.Event.Progress;
                    context.HistorySample = (itemId, new(playId, kind, Get(dto, "PositionTicks") as long?,
                        Get(dto, "IsPaused") is true));
                }
                if (report && user != null && PersonalYouTubeJobs.Current?.Remote is { Tv: { } tv } remote)
                {
                    if (cleanup && Get(dto, "PlaySessionId") is string playback)
                        tv.Stop(playback, user.Id, auth.Token);
                    else if (dto is MediaBrowser.Model.Session.PlaybackProgressInfo progress)
                        tv.PopulateReport(remote, progress, user, auth.Token);
                }
            }
            Current.Value = context; state = context; return true;
        }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "Before:" + error.GetBaseException().GetType().Name); Interlocked.Increment(ref _denied); result = Task.FromException<object>(Missing()); return false; }
    }
    internal static void Restore(Context context) { if (ReferenceEquals(Current.Value, context)) Current.Value = context.Previous; }
    private static bool BeforeStoppedUserData(BaseItem __1, ref bool __result)
    {
        var context = Current.Value;
        if (context?.Cleanup != true || context.UserId == null || __1 == null) return true;
        var source = __1.InternalId.ToString(CultureInfo.InvariantCulture);
        if (!context.Sources.Contains(source) || _bindings!.Find(source)?.OwnerUserId != context.UserId
            || _access!.DecideReference(source, context.CurrentUser()) != Access.Denied) return true;
        if (!context.Allowed()) throw Missing();
        // Continue native session/resource cleanup, but do not recreate user
        // data for a retired row (native SQLite foreign-key rejection).
        Interlocked.Increment(ref _retiredStops); __result = false; return false;
    }
    internal static Task<object> AfterExecute(Task<object> task, Context context) { Restore(context); return Complete(task, context); }
    private static async Task<object> Complete(Task<object> task, Context context)
    {
        object? result = null;
        try
        {
            result = await task.ConfigureAwait(false);
            if (!context.Allowed()) throw Missing();
            if (context.PersonalStart is { } id && context.CurrentUser() is { } user)
            {
                try { PersonalYouTubeJobs.Current?.Remote?.RecordStart(user, id); }
                catch (Exception) { PluginLog.Write("[YT] Could not save the last playback date."); }
            }
            if (context.HistorySample is { } report && context.UserId is { } owner
                && context.Target?.AdditionalUsers?.Length is not > 0 && context.Target?.UserInternalId == context.UserInternalId)
                _ = PersonalYouTubeJobs.Current?.Remote?.History?.Observe(owner, report.Item, report.Sample, DateTimeOffset.UtcNow);
            if (result == null) return null!;
            PersonalYouTubeItemListGate.RegisterWriter(result, context.UserId ?? ServerOwner, context.Allowed);
            return result;
        }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "Complete:" + error.GetBaseException().GetType().Name); PersonalYouTubeItemListGate.DiscardPrivateResult(result, context.Request.Response); throw Missing(); }
    }
    private static object SessionSnapshot(object service, SessionInfo[] sessions)
    {
        var context = Current.Value ?? throw Missing();
        var visible = sessions.Where(session => AllowTarget(session, context.CurrentUser(), false)).ToArray();
        // A public session may switch to foreign-private playback after its
        // snapshot is prepared. Revalidate every visible native session at
        // the final writer, including sessions that were initially public.
        context.VisibleSessions.UnionWith(visible);
        return SnapshotJson("Sessions", visible);
    }
    private static object QueueSnapshot(object service, QueryResult<BaseItemDto> queue) => SnapshotJson("Queue", queue);
    private static object SnapshotJson(string name, object payload)
    {
        var context = Current.Value ?? throw Missing();
        bool Denied(string source)
        {
            var decision = _access!.DecideReference(source, context.CurrentUser());
            // Public references can acquire private provenance while a
            // response waits. Remember them too, then resolve them afresh.
            if (decision != Access.Denied) context.Sources.Add(source);
            return decision == Access.Denied;
        }
        var filtered = PersonalYouTubeOutboundPayload.Filter(name, _json!.SerializeToString(payload), Denied);
        if (filtered.Drop || !context.Allowed()) throw Missing();
        Interlocked.Increment(ref _snapshots);
        // Keep an immutable typed snapshot so the native result factory can
        // honor XML and other negotiated formats just as the original route.
        var frozenType = payload is SessionInfo[] ? typeof(SessionSnapshots.SessionInfo[]) : payload.GetType();
        var frozen = _json.DeserializeFromString(filtered.Json, frozenType);
        return _results!.GetResult(context.Request, frozen,
            new Dictionary<string, string> { ["Cache-Control"] = "no-store, private" });
    }
}
