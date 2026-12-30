using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Services;
using HttpRequestOptions = MediaBrowser.Common.Net.HttpRequestOptions;

namespace FollowUpBFixture;

[Route("/FollowUpB/PushTransport", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class PushTransportRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public long ItemId { get; set; }
    public bool Pause { get; set; }
}
[Route("/FollowUpB/PushAttach", "POST")]
[Authenticated]
public sealed class PushAttachRequest : IReturn<object> { public string Kind { get; set; } = ""; }
[Route("/FollowUpB/PushSend", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class PushSendRequest : IReturn<object> { public string DeviceId { get; set; } = ""; public long ItemId { get; set; } }

public sealed partial class FixtureService
{
    private static readonly object PushProbeLock = new();
    private static readonly ManualResetEventSlim PushProbeRelease = new(true);
    private static readonly ConcurrentDictionary<long, (bool Case, bool Match, long Item)> PushWirePlans = new();
    private static TcpListener? PushListener;
    private static CancellationTokenSource? PushListenerCancel;
    private static bool PushHooksInstalled, PushProbePaused;
    private static HttpRequestOptions? PushPausedOptions;
    private static string PushProbeDevice = "";
    private static long PushProbeItem, PushWireSequence, PushWireRequests, PushWireMatches;
    private static int PushPort;
    private static object? PushFrame()
    {
        var context = Production("PersonalYouTubeEventGate").GetField("PushCurrent", Any)!.GetValue(null)!;
        return context.GetType().GetProperty("Value")!.GetValue(context);
    }
    private static string FieldText(object? value, string field) => value?.GetType().GetField(field, Any)?.GetValue(value) as string ?? "";
    private static string PushBody(HttpRequestOptions options)
    {
        var bytes = options.GetType().GetProperty("RequestContentBytes")!.GetValue(options);
        return bytes is ReadOnlyMemory<byte> memory && memory.Length > 0 ? Encoding.UTF8.GetString(memory.Span)
            : options.GetType().GetProperty("RequestContent")!.GetValue(options)?.ToString() ?? "";
    }
    private static bool SyntheticPush(HttpRequestOptions options)
    {
        if (FieldText(PushFrame(), "Device").StartsWith("followup-b-push-", StringComparison.Ordinal)) return true;
        if (!Uri.TryCreate(options.Url, UriKind.Absolute, out var uri)) return false;
        return uri.Host == "b-fixture.invalid" || uri.Host == "fcm.googleapis.com" && PushBody(options).Contains("b-fixture-push-", StringComparison.Ordinal)
            || uri.IsLoopback && uri.Port == 8060;
    }
    private static bool MatchesPush(HttpRequestOptions options)
        => PushProbeItem > 0 && Regex.IsMatch(Uri.UnescapeDataString(options.Url) + "\n" + PushBody(options),
            @"(?<![A-Za-z0-9])" + PushProbeItem.ToString(System.Globalization.CultureInfo.InvariantCulture) + @"(?![A-Za-z0-9])");
    private static void PausePush(HttpRequestOptions __0)
    {
        lock (PushProbeLock)
        {
            if (PushProbeRelease.IsSet || FieldText(PushFrame(), "Device") != PushProbeDevice || !MatchesPush(__0)) return;
            PushPausedOptions = __0; PushProbePaused = true;
        }
        try { if (!PushProbeRelease.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Push transport probe timed out."); }
        finally { lock (PushProbeLock) PushProbePaused = false; }
    }
    private static void RedirectPush(HttpRequestOptions __0)
    {
        if (!SyntheticPush(__0)) return;
        var uri = new Uri(__0.Url);
        var relevant = FieldText(PushFrame(), "Device") == PushProbeDevice && FieldText(PushFrame(), "Name") == "Play";
        var matched = relevant && MatchesPush(__0);
        var id = Interlocked.Increment(ref PushWireSequence);
        PushWirePlans[id] = (relevant, matched, PushProbeItem);
        // Preserve protocol fields but never forward credentials to the local
        // receiver or its counters. No raw URL/header/body is persisted.
        var query = uri.Query.TrimStart('?').Split('&').Where(pair => pair.Length > 0).Where(pair => {
            var parts = pair.Split('=', 2); var key = Uri.UnescapeDataString(parts[0]);
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
            return !Regex.IsMatch(key, "token|key|auth", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(value, "api_key|access_token|authorization", RegexOptions.IgnoreCase);
        });
        var suffix = string.Join("&", query);
        __0.Url = $"http://127.0.0.1:{PushPort}/wire/{id}" + uri.AbsolutePath + (suffix.Length == 0 ? "" : "?" + suffix);
        __0.RequestHeaders.Remove("Authorization");
        __0.GetType().GetProperty("LogRequest")!.SetValue(__0, false);
        __0.GetType().GetProperty("LogResponse")!.SetValue(__0, false);
        __0.GetType().GetProperty("LogErrors")!.SetValue(__0, false);
        __0.GetType().GetProperty("LogErrorResponseBody")!.SetValue(__0, false);
    }
    private static async Task AcceptPush(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                _ = ReceivePush(socket, cancellationToken);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }
    private static async Task ReceivePush(TcpClient socket, CancellationToken cancellationToken)
    {
        using (socket)
        using (var stream = socket.GetStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, true))
        {
            try
            {
                var first = await reader.ReadLineAsync().ConfigureAwait(false) ?? "";
                var match = Regex.Match(first, @" /wire/([0-9]+)/");
                var length = 0;
                for (var i = 0; i < 100; i++)
                {
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (string.IsNullOrEmpty(line)) break;
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[15..].Trim(), out length);
                    if (line.StartsWith("Expect: 100-continue", StringComparison.OrdinalIgnoreCase))
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"), cancellationToken).ConfigureAwait(false);
                }
                if (length is < 0 or > 65536) return;
                var body = new char[length]; var read = 0;
                while (read < body.Length)
                { var count = await reader.ReadAsync(body.AsMemory(read), cancellationToken).ConfigureAwait(false); if (count == 0) break; read += count; }
                if (match.Success && PushWirePlans.TryRemove(long.Parse(match.Groups[1].Value), out var plan))
                {
                    if (plan.Case) Interlocked.Increment(ref PushWireRequests);
                    if (plan.Match && Regex.IsMatch(Uri.UnescapeDataString(first) + "\n" + new string(body, 0, read),
                        @"(?<![A-Za-z0-9])" + plan.Item.ToString(System.Globalization.CultureInfo.InvariantCulture) + @"(?![A-Za-z0-9])"))
                        Interlocked.Increment(ref PushWireMatches);
                }
                var xml = first.Contains("query/apps", StringComparison.Ordinal) ? "<apps><app id=\"b-fixture-app\">Emby</app></apps>"
                    : "<active-app><app id=\"b-fixture-app\">Emby</app></active-app>";
                var firebase = first.Contains("messages:send", StringComparison.Ordinal);
                var payload = Encoding.UTF8.GetBytes(firebase ? "{\"name\":\"fixture-local-accepted\"}" : xml);
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {(firebase ? "application/json" : "application/xml")}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }
    public object Post(PushTransportRequest request)
    {
        lock (PushProbeLock)
        {
            if (request.Action == "Start")
            {
                if (PushListener == null)
                {
                    PushListener = new TcpListener(IPAddress.Loopback, 0); PushListener.Start();
                    PushPort = ((IPEndPoint)PushListener.LocalEndpoint).Port; PushListenerCancel = new();
                    _ = AcceptPush(PushListener, PushListenerCancel.Token);
                }
                if (!PushHooksInstalled)
                {
                    var client = (IHttpClient)Production("Plugin").GetMethod("ResolveService", Any)!
                        .MakeGenericMethod(typeof(IHttpClient)).Invoke(null, new object?[] { null })!;
                    var inherited = client.GetType().GetMethod("SendAsync", Any, null, new[] { typeof(HttpRequestOptions), typeof(string) }, null)!;
                    var native = inherited.DeclaringType!.GetMethod("SendAsync", Any | BindingFlags.DeclaredOnly, null,
                        new[] { typeof(HttpRequestOptions), typeof(string) }, null)!;
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
                    var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
                    var instance = Activator.CreateInstance(harmony, "followup-b.push-loopback")!;
                    foreach (var pair in new[] { (nameof(PausePush), 1000), (nameof(RedirectPush), 0) })
                    {
                        var patch = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!, typeof(FixtureService).GetMethod(pair.Item1, Any)!)!;
                        patch.GetType().GetField("priority")!.SetValue(patch, pair.Item2);
                        harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                            .Invoke(instance, new object?[] { native, patch, null, null, null });
                    }
                    PushHooksInstalled = true;
                }
            }
            else if (request.Action == "Begin")
            {
                if (!PushProbeRelease.IsSet) throw new InvalidOperationException("Push probe already armed.");
                if (!request.DeviceId.StartsWith("followup-b-push-", StringComparison.Ordinal) || _library.GetItemById(request.ItemId) == null) throw new ArgumentException("Synthetic probe required.");
                PushProbeDevice = request.DeviceId; PushProbeItem = request.ItemId; PushPausedOptions = null; PushProbePaused = false;
                if (request.Pause) PushProbeRelease.Reset();
            }
            else if (request.Action == "MutateDestination")
            {
                if (!PushProbePaused || PushPausedOptions == null) throw new InvalidOperationException("Actual transport must be paused.");
                var uri = new Uri(PushPausedOptions.Url);
                if (uri.Host == "fcm.googleapis.com")
                {
                    var body = System.Text.Json.Nodes.JsonNode.Parse(PushBody(PushPausedOptions))!;
                    body["message"]!["token"] = "b-fixture-push-other-destination";
                    PushPausedOptions.GetType().GetProperty("RequestContentBytes")!.SetValue(PushPausedOptions, (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(body.ToJsonString()));
                }
                else if (uri.Host == "b-fixture.invalid") PushPausedOptions.Url = "https://b-fixture.invalid/wns/other-destination";
                else { var changed = new UriBuilder(uri) { Host = "127.0.0.2" }; PushPausedOptions.Url = changed.Uri.ToString(); }
            }
            else if (request.Action == "Release") PushProbeRelease.Set();
            else if (request.Action == "Stop")
            {
                PushProbeRelease.Set();
                foreach (var session in _sessions.Sessions.Where(s => s.DeviceId.StartsWith("followup-b-push-", StringComparison.Ordinal)))
                    session.SessionControllers = Array.Empty<ISessionController>();
                PushListenerCancel?.Cancel(); PushListener?.Stop(); PushListener = null; PushWirePlans.Clear();
            }
            else if (request.Action != "State") throw new ArgumentException("Unknown push action.");
            return new { Started = PushListener != null, HooksInstalled = PushHooksInstalled, Paused = PushProbePaused,
                WireRequests = Interlocked.Read(ref PushWireRequests), MatchingPrivateReferences = Interlocked.Read(ref PushWireMatches) };
        }
    }
    public object Post(PushAttachRequest request)
    {
        var user = _authorization.GetAuthorizationInfo(Request).User;
        var context = (ISessionContext)Production("Plugin").GetMethod("ResolveService", Any)!.MakeGenericMethod(typeof(ISessionContext)).Invoke(null, new object?[] { null })!;
        var session = context.GetSession(Request);
        if (user?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true || !session.DeviceId.StartsWith("followup-b-push-", StringComparison.Ordinal)
            || session.UserInternalId != user.InternalId || PushListener == null) throw new ArgumentException("Actual synthetic owner session required.");
        var manager = _sessions.GetType(); string typeName;
        switch (request.Kind)
        {
            case "Roku":
                session.Capabilities.AppId = "b-fixture-app";
                manager.GetMethod("EnsureRokuController", Any)!.Invoke(_sessions, new object[] { session }); typeName = "RokuSessionController"; break;
            case "Firebase":
                manager.GetMethod("EnsureFirebaseController", Any)!.Invoke(_sessions, new object[] { session, "b-fixture-push-" + Guid.NewGuid().ToString("N") }); typeName = "FirebaseSessionController"; break;
            case "Wns":
                manager.GetMethod("EnsureWnsController", Any)!.Invoke(_sessions, new object[] { session, "https://b-fixture.invalid/wns/" + Guid.NewGuid().ToString("N") }); typeName = "WnsSessionController"; break;
            default: throw new ArgumentException("Unknown native controller.");
        }
        var controller = session.SessionControllers.Single(c => c.GetType().Name == typeName);
        // Emulate an already cached vendor authorization for the loopback
        // receiver. No vendor credentials or external OAuth request are used.
        if (request.Kind == "Firebase")
        {
            controller.GetType().GetField("_accessToken", Any)!.SetValue(controller, "b-fixture-cached-vendor");
            // This native implementation compares DateTime.Now ticks.
            controller.GetType().GetField("_expiresOn", Any)!.SetValue(controller, DateTime.Now.AddHours(1));
        }
        if (request.Kind == "Wns") controller.GetType().GetField("accessToken", Any)!.SetValue(controller, "b-fixture-cached-vendor");
        session.SessionControllers = new[] { controller };
        var guard = (Func<bool>?)Production("PersonalYouTubeEventGate").GetMethod("ReceiverGuard", Any)!.Invoke(null, new object[] { session, controller });
        return new { NativeType = controller.GetType().FullName, BoundByNativeFactory = guard?.Invoke() == true };
    }
    public async Task<object> Post(PushSendRequest request)
    {
        var session = _sessions.Sessions.Single(s => s.DeviceId == request.DeviceId);
        if (!request.DeviceId.StartsWith("followup-b-push-", StringComparison.Ordinal) || _library.GetItemById(request.ItemId) == null)
            throw new ArgumentException("Synthetic owner source required.");
        try
        {
            await _sessions.SendMessageToUserDeviceSessions(request.DeviceId, "Play", new MediaBrowser.Model.Session.PlayRequest {
                ItemIds = new[] { request.ItemId }, ControllingUserId = session.UserId,
                PlayCommand = MediaBrowser.Model.Session.PlayCommand.PlayNow }, CancellationToken.None);
            return new { Completed = true, ErrorType = "" };
        }
        catch (Exception error) { return new { Completed = false, ErrorType = error.GetBaseException().GetType().Name }; }
    }
}
