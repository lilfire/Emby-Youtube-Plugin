using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeEventGate
{
    private static readonly AsyncLocal<ReceiverRequest?> ReceiverRequests = new();
    private static readonly ConditionalWeakTable<ISessionController, ReceiverBox> Receivers = new();
    private sealed class ReceiverBox { internal ReceiverProof? Proof; }
    private sealed record ReceiverProof(SessionInfo Session, string SessionId, Guid UserId, long UserNumber,
        long DeviceNumber, string DeviceId, string Token, string Destination);
    private sealed class ReceiverRequest
    {
        internal readonly ReceiverProof Identity;
        internal readonly ReceiverRequest? Previous;
        internal volatile bool Active = true;
        internal ReceiverRequest(ReceiverProof identity) { Identity = identity; Previous = ReceiverRequests.Value; }
    }
    private static ReceiverProof? CaptureReceiver(IRequest request)
    {
        try
        {
            var auth = Plugin.ResolveService<IAuthorizationContext>()!.GetAuthorizationInfo(request);
            var user = auth.User;
            if (user == null || user.Policy.IsDisabled) return null;
            var session = Plugin.ResolveService<ISessionContext>()!.GetSession(request);
            if (session.UserInternalId != user.InternalId || !Guid.TryParse(session.UserId, out var sessionUser) || sessionUser != user.Id
                || !PersonalYouTubeItemListGate.UserDeviceTokenActive(auth.Token, user.InternalId, session.InternalDeviceId, session.DeviceId)) return null;
            return new(session, session.Id, user.Id, user.InternalId, session.InternalDeviceId, session.DeviceId, auth.Token, "");
        }
        catch { return null; }
    }
    private static bool ReceiverCurrent(ReceiverProof proof, ISessionController controller)
    {
        var user = _users!.GetUserById(proof.UserNumber);
        return Snapshot().Installed && user != null && user.Id == proof.UserId && !user.Policy.IsDisabled
            && proof.Session.Id == proof.SessionId && proof.Session.UserInternalId == proof.UserNumber
            && Guid.TryParse(proof.Session.UserId, out var sessionUser) && sessionUser == proof.UserId
            && proof.Session.InternalDeviceId == proof.DeviceNumber && proof.Session.DeviceId == proof.DeviceId
            && PersonalYouTubeItemListGate.UserDeviceTokenActive(proof.Token, proof.UserNumber, proof.DeviceNumber, proof.DeviceId)
            && _sessions!.Sessions.Any(session => ReferenceEquals(session, proof.Session))
            && proof.Session.SessionControllers.Any(current => ReferenceEquals(current, controller))
            && (controller.GetType().GetProperty("Session", All) is not PropertyInfo boundSession
                || ReferenceEquals(boundSession.GetValue(controller), proof.Session))
            && Destination(proof.Session, controller) == proof.Destination;
    }
    private static string Destination(SessionInfo session, ISessionController controller)
    {
        var type = controller.GetType();
        var values = new[] { type.FullName, session.RemoteEndPoint?.ToString(), session.Client, session.ApplicationVersion, session.Capabilities?.AppId,
            type.GetField("_pushToken", All)?.GetValue(controller) as string,
            type.GetField("channelUri", All)?.GetValue(controller) as string };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", values))));
    }
    // Trusted controller factories can enroll only against their actual
    // authenticated native session. A DeviceId or another active token of the
    // same account cannot establish or renew this proof by itself.
    internal static bool BindReceiver(SessionInfo session, ISessionController controller, IRequest request)
    {
        var identity = CaptureReceiver(request);
        return identity != null && BindReceiver(session, controller, identity);
    }
    private static bool BindReceiver(SessionInfo session, ISessionController controller, ReceiverProof identity)
    {
        if (!ReferenceEquals(session, identity.Session) || !session.SessionControllers.Any(current => ReferenceEquals(current, controller))) return false;
        var proof = identity with { Destination = Destination(session, controller) };
        var box = Receivers.GetValue(controller, _ => new());
        lock (box) box.Proof = proof;
        return true;
    }
    private static Func<bool>? ReceiverGuard(SessionInfo session, ISessionController controller)
    {
        // A native WebSocket controller multiplexes independently authorized
        // connections. The final SendAsync hook checks each connection token.
        if (controller.GetType().FullName == "Emby.Server.Implementations.Session.WebSocketController") return null;
        if (!Receivers.TryGetValue(controller, out var box)) return () => false;
        ReceiverProof? proof;
        lock (box) proof = box.Proof;
        if (proof == null || !ReferenceEquals(proof.Session, session)) return () => false;
        return () => { lock (box) return ReferenceEquals(box.Proof, proof) && ReceiverCurrent(proof, controller); };
    }
    private static void BeforeReceiverRequest(IRequest __2, out ReceiverRequest? __state)
    {
        __state = null;
        if (!_installed || CaptureReceiver(__2) is not ReceiverProof identity) return;
        __state = new(identity); ReceiverRequests.Value = __state;
    }
    private static void AfterReceiverRequest(ref Task<object> __result, ReceiverRequest? __state)
    {
        if (__state == null) return;
        ReceiverRequests.Value = __state.Previous;
        __result = EndReceiverRequest(__result, __state);
    }
    private static async Task<object> EndReceiverRequest(Task<object> task, ReceiverRequest state)
    { try { return await task.ConfigureAwait(false); } finally { state.Active = false; } }
    private static Exception? ReceiverRequestFailed(Exception? __exception, ReceiverRequest? __state)
    {
        if (__exception != null && __state != null) { __state.Active = false; ReceiverRequests.Value = __state.Previous; }
        return __exception;
    }
    private static void AfterEnsureReceiver(SessionInfo __0)
    {
        var request = ReceiverRequests.Value;
        if (request is not { Active: true } || !ReferenceEquals(request.Identity.Session, __0)) return;
        foreach (var controller in __0.SessionControllers.Where(controller => controller.GetType().FullName is
            "Emby.Server.Implementations.Session.FirebaseSessionController" or "Emby.Server.Implementations.Session.RokuSessionController"
            or "Emby.Server.Implementations.Session.WnsSessionController")) BindReceiver(__0, controller, request.Identity);
    }
    private static void InstallReceiverHooks(Assembly harmonyAssembly, object harmony, Type sessions)
    {
        void Hook(MethodInfo method, string hash, string callback, string kind)
        {
            if (Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!)) != hash)
                throw new InvalidOperationException("Unsupported receiver enrollment contract.");
            var handler = typeof(PersonalYouTubeEventGate).GetMethod(callback, All)!;
            var patch = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!, handler)!;
            var arguments = new object?[] { method, null, null, null, null };
            arguments[kind == "Prefixes" ? 1 : kind == "Postfixes" ? 2 : 4] = patch;
            _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5).Invoke(harmony, arguments);
            Hooks.Add((method, handler, kind));
        }
        var execute = sessions.Assembly.GetType("Emby.Server.Implementations.Services.ServiceController", true)!.GetMethods(All)
            .Single(m => m.Name == "Execute" && m.GetParameters().Length == 4 && m.ReturnType == typeof(Task<object>));
        const string hash = "8BA7FF537CD85A04E017952B69ED59468D65F557CCC3D62ACB14CBE24EF4F2CA";
        Hook(execute, hash, nameof(BeforeReceiverRequest), "Prefixes");
        Hook(execute, hash, nameof(AfterReceiverRequest), "Postfixes");
        Hook(execute, hash, nameof(ReceiverRequestFailed), "Finalizers");
        foreach (var contract in new[] {
            ("EnsureFirebaseController", "81405D5EC8DCF9AC25DFFD025F5BE1A744F83019B27841B5746BF07770137B21"),
            ("EnsureRokuController", "502BEE68209FAB88D5632D3F71D78C792B116C80CA6B3CC5B7D4907ADFABACEF"),
            ("EnsureWnsController", "249F2D64D6F28FF3973F83974DF5E33E9F30049DB99422C6D30543DD8527BD6E") })
            Hook(sessions.GetMethods(All).Single(m => m.Name == contract.Item1), contract.Item2, nameof(AfterEnsureReceiver), "Postfixes");
    }
}
