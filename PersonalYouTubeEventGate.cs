using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Serialization;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;

namespace Emby.YouTubePlugin;

// Experimental per-recipient controller boundary; not enabled in production
// until native dispatch, token revocation and late-controller tests pass.
internal static partial class PersonalYouTubeEventGate
{
    private const string Owner = "emby.youtubeplugin.personal-events";
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static ILibraryManager? _library;
    private static IUserManager? _users;
    private static IJsonSerializer? _json;
    private static ISessionManager? _sessions;
    private static PersonalYouTubeNativeAccess? _access;
    private static PersonalYouTubePublicationJournal? _journal;
    private static Type? _harmony;
    private static readonly List<(MethodInfo Method, MethodInfo Callback, string Kind)> Hooks = new();
    private static MethodInfo? _dispatch;
    private static readonly MethodInfo CloneSession = typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static bool _installed;
    private static string _error = "NotInitialized";
    private static long _checked, _filtered, _dropped, _forwarded;
    private static string _lastFailure = "";
    private static int _payloadTypes;
    private static string _lastPayload = "";
    internal static bool IsSyncNotificationPatch(MethodBase method, string kind, object patch)
        => _installed && kind == "Transpilers" && (method.DeclaringType?.FullName?.StartsWith("Emby.Server.Sync.SyncNotificationEntryPoint+", StringComparison.Ordinal) == true
                || method.DeclaringType?.FullName?.StartsWith("Emby.Server.Sync.DownloadNotificationScheduledTask+", StringComparison.Ordinal) == true)
            && (string?)patch.GetType().GetField("owner")!.GetValue(patch) == Owner
            && Hooks.Any(hook => hook.Method == method && hook.Kind == kind
                && (MethodInfo?)patch.GetType().GetProperty("PatchMethod")!.GetValue(patch) == hook.Callback);
    internal sealed record State(bool Installed, string Error, long Checked, long Filtered, long Dropped, string LastFailure, int PayloadTypes, string LastPayload, long ForwardersEntered,
        long NativePushDispatches, long NativePushDenied);
    internal static State Snapshot()
    {
        try
        {
            var installed = _installed && Hooks.Count > 0 && Hooks.All(hook =>
            {
                var info = _harmony!.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object?[] { hook.Method });
                var entries = info?.GetType().GetField(hook.Kind)?.GetValue(info) as System.Collections.IEnumerable;
                return entries != null && entries.Cast<object>().Any(entry =>
                    (string?)entry.GetType().GetField("owner")!.GetValue(entry) == Owner
                    && (MethodInfo?)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry) == hook.Callback);
            });
            return new(installed, installed ? "" : _error, Interlocked.Read(ref _checked), Interlocked.Read(ref _filtered), Interlocked.Read(ref _dropped), Volatile.Read(ref _lastFailure), _payloadTypes, Volatile.Read(ref _lastPayload), Interlocked.Read(ref _forwarded), Interlocked.Read(ref _pushChecked), Interlocked.Read(ref _pushDenied));
        }
        catch { return new(false, "PatchVerificationFailed", _checked, _filtered, _dropped, Volatile.Read(ref _lastFailure), _payloadTypes, Volatile.Read(ref _lastPayload), Interlocked.Read(ref _forwarded), Interlocked.Read(ref _pushChecked), Interlocked.Read(ref _pushDenied)); }
    }
    internal static void Install(ILibraryManager library, string directory)
    {
        if (_installed) return;
        try
        {
            _library = library; _users = Plugin.ResolveService<IUserManager>() ?? throw new InvalidOperationException();
            _json = Plugin.ResolveService<IJsonSerializer>() ?? throw new InvalidOperationException();
            _sessions = Plugin.ResolveService<ISessionManager>() ?? throw new InvalidOperationException();
            _access = new(directory, library); _journal = new(directory);
            var native = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.Implementations.Session.SessionManager"))
                .Single(t => t != null)!;
            var wrapper = native.GetMethods(All).Single(method => method.Name == "SendMessageToSession" && method.GetParameters().Length == 5);
            _dispatch = wrapper;
            if (Convert.ToHexString(SHA256.HashData(wrapper.GetMethodBody()!.GetILAsByteArray()!))
                    != "526B73583C497A63B1EA86510D33E015B2854E739994F0F14746695240192A3D")
                throw new InvalidOperationException("Unsupported session dispatch.");
            var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
            _harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var instance = Activator.CreateInstance(_harmony, Owner);
            void Hook(MethodInfo method, string callbackName)
            {
                var prefix = typeof(PersonalYouTubeEventGate).GetMethod(callbackName, All)!;
                var callback = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!, prefix)!;
                callback.GetType().GetField("priority")!.SetValue(callback, 800);
                _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(instance, new object?[] { method, callback, null, null, null });
                Hooks.Add((method, prefix, "Prefixes"));
            }
            var sites = PersonalYouTubeSessionPayloadTypes.DiscoverCallSites();
            _payloadTypes = sites.SelectMany(site => site.Target.GetGenericArguments()).Distinct().Count();
            using var adapterResource = typeof(PersonalYouTubeEventGate).Assembly.GetManifestResourceStream("Emby.YouTubePlugin.Embedded.PersonalYouTubeEventAdapter.dll")
                ?? throw new InvalidOperationException("Event adapter missing.");
            var adapterAssembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "PersonalYouTubeEventAdapter")
                ?? AssemblyLoadContext.Default.LoadFromStream(adapterResource);
            var adapter = adapterAssembly.GetType("Emby.YouTubePlugin.RuntimeAdapters.EventAdapter", true)!;
            adapter.GetField("Redirect")!.SetValue(null, (Func<MethodInfo, MethodInfo?>)Bridge);
            var transpiler = adapter.GetMethod("Transpile")!;
            foreach (var caller in sites.Where(site => Bridge(site.Target) != null && !site.Caller.ContainsGenericParameters
                && site.Caller.DeclaringType?.Assembly != typeof(PersonalYouTubeEventGate).Assembly).Select(site => site.Caller).Distinct())
            {
                var callback = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!, transpiler)!;
                _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(instance, new object?[] { caller, null, null, callback, null });
                Hooks.Add((caller, transpiler, "Transpilers"));
            }
            var socket = native.Assembly.GetType("Emby.Server.Implementations.HttpServer.WebSocketConnection", true)!;
            var textSend = socket.GetMethod("SendAsync", All, null, new[] { typeof(ReadOnlyMemory<char>), typeof(CancellationToken) }, null)!;
            if (Convert.ToHexString(SHA256.HashData(textSend.GetMethodBody()!.GetILAsByteArray()!))
                != "8EA06EC56793CADC8BE51ED038A0C894ABF332BB5F357A9624FA7B90D49CA774")
                throw new InvalidOperationException("Unsupported WebSocket transport.");
            Hook(textSend, nameof(BeforeSocketText));
            InstallReceiverHooks(assembly, instance!, native);
            InstallPushTransport(assembly, instance!, native.Assembly);
            _installed = true; _error = "PatchLost";
        }
        catch (Exception error) { _installed = false; _error = "UnsupportedEventContract:" + error.GetBaseException().GetType().Name + ":" + error.GetBaseException().Message; }
    }
    private static bool BeforeSocketText(object __instance, ref ReadOnlyMemory<char> __0, ref Task __result)
    {
        try
        {
            var text = __0.ToString();
            if (text.Length == 0 || text[0] != '{') return true;
            var socketType = __instance.GetType();
            var user = socketType.GetProperty("User")!.GetValue(__instance) as User;
            var url = Convert.ToString(socketType.GetProperty("Url")!.GetValue(__instance)) ?? "";
            var query = url.Contains('?') ? url.Substring(url.IndexOf('?') + 1) : "";
            var token = query.Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2
                && Uri.UnescapeDataString(pair[0]).Equals("api_key", StringComparison.OrdinalIgnoreCase)).Select(pair => Uri.UnescapeDataString(pair[1])).SingleOrDefault();
            var active = user != null && PersonalYouTubeItemListGate.UserTokenActive(token, user.InternalId);
            var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException();
            var name = root["MessageType"]?.GetValue<string>() ?? "";
            if (root["Data"] is not JsonNode payload)
            {
                if (name != "SyncItemsReady") return true;
                Interlocked.Increment(ref _dropped); __result = Task.CompletedTask; return false;
            }
            var filtered = FilterJson(name, payload.ToJsonString(), active ? user!.InternalId : 0,
                active ? PersonalYouTubeItemListGate.ActiveTokenDevice(token, user!.InternalId) : null);
            if (filtered.Drop) { __result = Task.CompletedTask; return false; }
            if (filtered.Changed)
            {
                root["Data"] = JsonNode.Parse(filtered.Json);
                __0 = root.ToJsonString().AsMemory();
            }
            return true;
        }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "WebSocket:" + error.GetBaseException().GetType().Name); Interlocked.Increment(ref _dropped); __result = Task.CompletedTask; return false; }
    }
    private static MethodInfo? Bridge(MethodInfo method)
    {
        if (ForwardBridge(method) is MethodInfo forwarder) return forwarder;
        if (!method.IsGenericMethod || method.ContainsGenericParameters || method.GetGenericArguments().Length != 1
            || method.DeclaringType != typeof(ISessionManager) && method.DeclaringType?.FullName != "Emby.Server.Implementations.Session.SessionManager") return null;
        var p = method.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        var t = method.GetGenericArguments()[0];
        string? name = method.Name switch {
            "SendMessageToUserSessions" when p.SequenceEqual(new[] { typeof(long[]), typeof(string), t, typeof(CancellationToken) }) => nameof(SendUserSessions),
            "SendMessageToUserSessions" when p.SequenceEqual(new[] { typeof(long[]), typeof(string), typeof(Func<>).MakeGenericType(t), typeof(CancellationToken) }) => nameof(SendUserSessionsFactory),
            "SendMessageToAdminSessions" when p.SequenceEqual(new[] { typeof(string), t, typeof(CancellationToken) }) => nameof(SendAdminSessions),
            "SendMessageToUserDeviceSessions" when p.SequenceEqual(new[] { typeof(string), typeof(string), t, typeof(CancellationToken) }) => nameof(SendDeviceSessions),
            "SendMessageToUserDeviceAndAdminSessions" when p.SequenceEqual(new[] { typeof(string), typeof(string), t, typeof(CancellationToken) }) => nameof(SendDeviceAndAdminSessions),
            "SendMessageToSession" when p.SequenceEqual(new[] { typeof(SessionInfo), typeof(string), t, typeof(CancellationToken) }) => nameof(SendSession),
            _ => null
        };
        return name == null ? null : typeof(PersonalYouTubeEventGate).GetMethod(name, All)!.MakeGenericMethod(t);
    }
    private static Task SendUserSessions<T>(ISessionManager manager, long[] userIds, string name, T data, CancellationToken cancellationToken)
    {
        // The real SessionInfo and controller array stay intact. Only the
        // native delivery invocation sees these temporary recipient wrappers.
        var sessions = manager.Sessions.Where(session => userIds.Any(session.ContainsUser)).ToArray();
        return Task.WhenAll(sessions.Select(session => Deliver(manager, session, false, name, data, cancellationToken)));
    }
    private static Task SendUserSessionsFactory<T>(ISessionManager manager, long[] userIds, string name, Func<T> factory, CancellationToken cancellationToken)
    {
        // Native resolves recipients first and evaluates the factory once,
        // only when at least one session matches. Keep the same snapshot.
        var sessions = manager.Sessions.Where(session => userIds.Any(session.ContainsUser)).ToArray();
        if (sessions.Length == 0) return Task.CompletedTask;
        var data = factory();
        return Task.WhenAll(sessions.Select(session => Deliver(manager, session, false, name, data, cancellationToken)));
    }
    private static Task SendAdminSessions<T>(ISessionManager manager, string name, T data, CancellationToken cancellationToken)
    {
        var admins = _users!.GetUserIdList(new MediaBrowser.Model.Querying.UserQuery { IsAdministrator = true }, cancellationToken);
        return Task.WhenAll(manager.Sessions.Where(session => admins.Any(session.ContainsUser))
            .Select(session => Deliver(manager, session, true, name, data, cancellationToken)));
    }
    private static Task SendDeviceSessions<T>(ISessionManager manager, string device, string name, T data, CancellationToken cancellationToken)
        => Task.WhenAll(manager.Sessions.Where(session => string.Equals(session.DeviceId, device, StringComparison.OrdinalIgnoreCase))
            .Select(session => Deliver(manager, session, false, name, data, cancellationToken)));
    private static Task SendDeviceAndAdminSessions<T>(ISessionManager manager, string device, string name, T data, CancellationToken cancellationToken)
        => Task.WhenAll(manager.Sessions.Where(session => string.Equals(session.DeviceId, device, StringComparison.OrdinalIgnoreCase)
                || _users!.GetUserById(session.UserInternalId)?.Policy.IsAdministrator == true)
            .Select(session => Task.Run(() => Deliver(manager, session, !string.Equals(session.DeviceId, device, StringComparison.OrdinalIgnoreCase), name, data, cancellationToken), cancellationToken)));
    private static Task SendSession<T>(ISessionManager manager, SessionInfo session, string name, T data, CancellationToken cancellationToken)
        => Deliver(manager, session, false, name, data, cancellationToken);
    private static Task Deliver<T>(ISessionManager manager, SessionInfo session, bool requireUserInterface, string name, T data, CancellationToken cancellationToken)
    {
        var delivery = (SessionInfo)CloneSession.Invoke(session, null)!;
        // Native uses a concrete WebSocketController check for UI-only sends.
        // Apply it before wrapping, then keep native dispatch and fallback.
        delivery.SessionControllers = session.SessionControllers.Where(controller => !requireUserInterface
                || controller.GetType().FullName == "Emby.Server.Implementations.Session.WebSocketController")
            .Select(controller => (ISessionController)new RecipientController(session, controller)).ToArray();
        return (Task)_dispatch!.MakeGenericMethod(typeof(object)).Invoke(manager,
            new object?[] { delivery, false, name, data, cancellationToken })!;
    }
    private sealed class RecipientController : ISessionController
    {
        private readonly SessionInfo _session;
        private readonly ISessionController _inner;
        private readonly Func<bool>? _sender;
        private readonly Func<bool>? _receiver;
        internal RecipientController(SessionInfo session, ISessionController inner) { _session = session; _inner = inner; _sender = PersonalYouTubeSessionGate.SenderGuard(); _receiver = ReceiverGuard(session, inner); }
        public bool IsSessionActive => _inner.IsSessionActive;
        public bool SupportsMediaControl => _inner.SupportsMediaControl;
        public int Priority => _inner.Priority;
        public bool SupportsMessage(string name) => _inner.SupportsMessage(name);
        public Task SendMessage<T>(string name, string messageId, T data, CancellationToken cancellationToken)
        {
            try
            {
                if (_sender?.Invoke() == false) { Interlocked.Increment(ref _dropped); return Task.CompletedTask; }
                var active = (_receiver?.Invoke() ?? true) && _sessions!.Sessions.Any(session => ReferenceEquals(session, _session))
                    && _session.SessionControllers.Any(controller => ReferenceEquals(controller, _inner));
                var push = NativePush(_inner);
                var filtered = FilterObject(name, data, active ? _session.UserInternalId : 0, active ? _session.DeviceId : null, push);
                return filtered.Drop ? Task.CompletedTask : push ? SendBoundPush(_session, _inner, _receiver, _sender,
                    name, messageId, (T)filtered.Value!, active ? _session.UserInternalId : 0, cancellationToken)
                    : _inner.SendMessage(name, messageId, (T)filtered.Value!, cancellationToken);
            }
            catch (Exception error) { Volatile.Write(ref _lastFailure, "Controller:" + error.GetBaseException().GetType().Name); Interlocked.Increment(ref _dropped); return Task.CompletedTask; }
        }
    }
    internal static (bool Drop, bool Changed, object? Value) FilterObject(string name, object? value, long userId, string? device = null, bool freeze = false)
    {
        Volatile.Write(ref _lastPayload, name + ":" + (value?.GetType().FullName ?? "null"));
        if (value == null)
        {
            var empty = FilterJson(name, "null", userId, device);
            return (empty.Drop, empty.Changed, null);
        }
        var result = FilterJson(name, _json!.SerializeToString(value), userId, device);
        if (result.Drop) return (true, true, null);
        if (!result.Changed && !freeze) return (false, false, value);
        object clone;
        var type = value.GetType();
        if (type.IsDefined(typeof(CompilerGeneratedAttribute), false) && type.Name.Contains("AnonymousType", StringComparison.Ordinal))
        {
            // Emby's serializer can create an anonymous object with default
            // readonly fields. Reconstruct its actual constructor instead.
            var constructor = type.GetConstructors().Single();
            var properties = JsonNode.Parse(result.Json)!.AsObject();
            clone = constructor.Invoke(constructor.GetParameters().Select(parameter =>
            {
                if (!properties.TryGetPropertyValue(parameter.Name!, out var node)) throw new InvalidDataException("Anonymous payload property missing.");
                return node == null ? null : _json.DeserializeFromString(node.ToJsonString(), parameter.ParameterType);
            }).ToArray());
        }
        else clone = _json.DeserializeFromString(result.Json, type);
        return (false, true, clone);
    }
    private static PersonalYouTubeOutboundPayload.Result FilterJson(string name, string json, long userId, string? device = null)
    {
        Interlocked.Increment(ref _checked);
        var user = userId == 0 ? null : _users!.GetUserById(userId);
        if (user?.Policy.IsDisabled == true) user = null;
        if (PersonalYouTubeSyncGate.EventAllowed(name, json, user, device) is bool jobAllowed)
        {
            if (!jobAllowed) { Interlocked.Increment(ref _dropped); return new(true, true, ""); }
            return new(false, false, json);
        }
        var snapshot = _journal!.ReadSnapshot();
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Denied(string reference)
        {
            if (known.TryGetValue(reference, out var result)) return result;
            return known[reference] = _access!.DecideReference(reference, user) == Access.Denied;
        }
        var result = PersonalYouTubeOutboundPayload.Filter(name, json, Denied);
        if (result.Drop) { Volatile.Write(ref _lastFailure, "PayloadDropped"); Interlocked.Increment(ref _dropped); }
        else if (result.Changed) Interlocked.Increment(ref _filtered);
        return result;
    }
}
