using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Session;
using HttpRequestOptions = MediaBrowser.Common.Net.HttpRequestOptions;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeEventGate
{
    private static readonly AsyncLocal<PushSend?> PushCurrent = new();
    private static long _pushChecked, _pushDenied;
    private static bool NativePush(ISessionController controller) => controller.GetType().FullName is
        "Emby.Server.Implementations.Session.FirebaseSessionController" or
        "Emby.Server.Implementations.Session.RokuSessionController" or
        "Emby.Server.Implementations.Session.WnsSessionController";
    private sealed class PushSend
    {
        internal readonly string Name, Json, Device, Kind, PushToken, Channel, RokuBase, RokuApp;
        internal readonly long User;
        internal readonly Func<bool>? Receiver, Sender;
        internal volatile bool Active = true;
        internal PushSend(SessionInfo session, ISessionController controller, Func<bool>? receiver, Func<bool>? sender,
            string name, object value, long user)
        {
            Name = name; Json = _json!.SerializeToString(value); Device = session.DeviceId; User = user;
            Receiver = receiver; Sender = sender; Kind = controller.GetType().Name;
            PushToken = controller.GetType().GetField("_pushToken", All)?.GetValue(controller) as string ?? "";
            Channel = controller.GetType().GetField("channelUri", All)?.GetValue(controller) as string ?? "";
            RokuBase = controller.GetType().GetProperty("PostUrl", All)?.GetValue(controller) as string ?? "";
            RokuApp = session.Capabilities?.AppId ?? "";
        }
        internal bool Allowed(HttpRequestOptions options)
        {
            if (!Active || !Snapshot().Installed || Sender?.Invoke() == false) return false;
            var current = Receiver?.Invoke() == true ? User : 0;
            var projection = FilterJson(Name, Json, current, current > 0 ? Device : null);
            return !projection.Drop && !projection.Changed && DestinationAllowed(options);
        }
        private bool DestinationAllowed(HttpRequestOptions options)
        {
            if (!Uri.TryCreate(options.Url, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0) return false;
            if (Kind == "RokuSessionController")
            {
                if (!Uri.TryCreate(RokuBase, UriKind.Absolute, out var expected) || uri.Scheme != expected.Scheme
                    || uri.Host != expected.Host || uri.Port != expected.Port) return false;
                return !(uri.AbsolutePath.StartsWith("/input/", StringComparison.Ordinal) || uri.AbsolutePath.StartsWith("/launch/", StringComparison.Ordinal))
                    || Uri.UnescapeDataString(uri.AbsolutePath.Split('/').ElementAtOrDefault(2) ?? "") == RokuApp;
            }
            if (uri.Scheme != "https" || !uri.IsDefaultPort) return false;
            if (Kind == "WnsSessionController") return options.Url == Channel
                || options.Url == "https://login.live.com/accesstoken.srf";
            if (Kind != "FirebaseSessionController") return false;
            if (uri.Host is "oauth2.googleapis.com" or "www.googleapis.com")
                return uri.AbsolutePath is "/token" or "/oauth2/v4/token";
            if (uri.Host != "fcm.googleapis.com" || PushToken.Length == 0) return false;
            // Check the actual serialized destination as well as the current
            // controller proof: a changed-then-restored token must not allow
            // a request already constructed for a different destination.
            var bytes = options.GetType().GetProperty("RequestContentBytes")!.GetValue(options);
            var content = bytes is ReadOnlyMemory<byte> memory && memory.Length > 0 ? Encoding.UTF8.GetString(memory.Span)
                : options.GetType().GetProperty("RequestContent")!.GetValue(options)?.ToString() ?? "";
            var body = JsonNode.Parse(content);
            return (body?["message"]?["token"]?.GetValue<string>() ?? body?["to"]?.GetValue<string>()) == PushToken;
        }
    }
    private static Task SendBoundPush<T>(SessionInfo session, ISessionController controller, Func<bool>? receiver, Func<bool>? sender,
        string name, string messageId, T data, long user, CancellationToken cancellationToken)
    {
        var previous = PushCurrent.Value;
        var frame = new PushSend(session, controller, receiver, sender, name, data!, user);
        PushCurrent.Value = frame;
        try { return CompletePush(controller.SendMessage(name, messageId, data, cancellationToken), frame); }
        catch { frame.Active = false; throw; }
        finally { PushCurrent.Value = previous; }
    }
    private static async Task CompletePush(Task task, PushSend frame)
    { try { await task.ConfigureAwait(false); } finally { frame.Active = false; } }
    private static bool BeforePushHttp(HttpRequestOptions __0, ref Task<HttpResponseInfo> __result)
    {
        if (PushCurrent.Value is not PushSend frame) return true;
        Interlocked.Increment(ref _pushChecked);
        try { if (frame.Allowed(__0)) return true; }
        catch (Exception error) { Volatile.Write(ref _lastFailure, "PushTransport:" + error.GetBaseException().GetType().Name); }
        Interlocked.Increment(ref _pushDenied);
        __result = Task.FromException<HttpResponseInfo>(new ResourceNotFoundException("Session not found."));
        return false;
    }
    private static void InstallPushTransport(Assembly harmonyAssembly, object harmony, Assembly nativeAssembly)
    {
        var contracts = new Dictionary<string, (string Wrapper, string Move)> {
            ["FirebaseSessionController"] = ("67FEF1390FEA9FEB1B22358B324904D0552363F3BBE0286439E8CE7AEBA84CF3", "4265753F0663D91502B21A64BF446BD95CD57262F8F1A16F960A4BF8F345FC8B"),
            ["RokuSessionController"] = ("DA972E3F25154220B7527320AC8CF6F96A14D70C0FD3DCBF05F802A40177066C", "4C1971D7D5B5831417B9349F83674254209CD0AED557438651A3DE6F323BBE63"),
            ["WnsSessionController"] = ("C1E82AFAB6C9FFB1BFD1165AC1337CFF968CD979CEE475798AEA22BBC6949CD9", "3CCD6E654E019EA9FB41AEB55DAA3CA2517016ACB1AA59A74E577682C5FB9B40") };
        string Hash(MethodInfo method) => Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!));
        foreach (var contract in contracts)
        {
            var type = nativeAssembly.GetType("Emby.Server.Implementations.Session." + contract.Key, true)!;
            var send = type.GetMethods(All).Single(m => m.Name == "SendMessage" && m.IsGenericMethodDefinition);
            var move = send.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType.GetMethod("MoveNext", All)!;
            if (Hash(send) != contract.Value.Wrapper || !PersonalYouTubeNativeContractHash.Matches(Hash(move), contract.Value.Move)) throw new InvalidOperationException("Unsupported native push producer.");
        }
        var client = Plugin.ResolveService<IHttpClient>() ?? throw new InvalidOperationException();
        var inherited = client.GetType().GetMethod("SendAsync", All, null, new[] { typeof(HttpRequestOptions), typeof(string) }, null)!;
        var native = inherited.DeclaringType!.GetMethod("SendAsync", All | BindingFlags.DeclaredOnly, null,
            new[] { typeof(HttpRequestOptions), typeof(string) }, null)!;
        if (native.DeclaringType?.FullName != "Emby.Server.Implementations.HttpClientManager.BaseHttpClientManager"
            || native.ReturnType != typeof(Task<HttpResponseInfo>) || Hash(native) != "8C750683CBC63852E8C1262126B0D0617922558794C09640991C7D10EB9D1416")
            throw new InvalidOperationException("Unsupported native HTTP transport.");
        var callback = typeof(PersonalYouTubeEventGate).GetMethod(nameof(BeforePushHttp), All)!;
        var patch = Activator.CreateInstance(harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!, callback)!;
        patch.GetType().GetField("priority")!.SetValue(patch, 800);
        _harmony!.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
            .Invoke(harmony, new object?[] { native, patch, null, null, null });
        Hooks.Add((native, callback, "Prefixes"));
    }
}
