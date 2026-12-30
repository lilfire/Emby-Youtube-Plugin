using System.Collections.Concurrent;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpB/LiveGate", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class LiveGateRequest : IReturn<object> { }
[Route("/FollowUpB/LiveFixture", "GET,POST,DELETE")]
[Authenticated(Roles = "Admin")]
public sealed class LiveFixtureRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public long ItemId { get; set; }
}
public sealed partial class FixtureService
{
    private static IMediaSourceProvider? LiveProvider;
    private static BFileProviderState? LiveProviderState;
    private static MethodInfo? RemovedLiveLookup, RemovedLiveCallback;
    private static readonly ConcurrentDictionary<string, bool> RealtimeLiveSources = new(StringComparer.Ordinal);
    private static bool RealtimeLiveHook;
    public object Get(LiveGateRequest request) => Production("PersonalYouTubeLiveGate").GetMethod("Snapshot", Any)!.Invoke(null, null)!;
    public object Post(LiveGateRequest request)
    {
        Production("PersonalYouTubeLiveGate").GetMethod("Install", Any)!.Invoke(null, new object[] { _library, _authorization, Personal, _results });
        return Get(request);
    }
    private bool IsLiveFixture(BaseItem item)
    {
        if (item is not Video || !File.Exists(item.Path)) return false;
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", item.InternalId);
        if (proof != null && Get(proof, "Path") as string == item.Path && Get(proof, "Owner") is Guid owner)
            return _users.GetUserById(owner)?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) == true;
        var media = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_paths.ProgramDataPath)!, "media", "native-client")) + Path.DirectorySeparatorChar;
        var linuxMedia = Path.GetFullPath(Path.Combine(_paths.ProgramDataPath, "b-fixture-media")) + Path.DirectorySeparatorChar;
        return (Path.GetFullPath(item.Path).StartsWith(media, StringComparison.OrdinalIgnoreCase)
            || Path.GetFullPath(item.Path).StartsWith(linuxMedia, StringComparison.Ordinal))
            && Path.GetFileName(item.Path) is "PrivateNativeVideo_a_client.mp4" or "PrivateNativeVideo_b_client.mp4";
    }
    public object Post(LiveFixtureRequest request)
    {
        if (request.Action is "RealtimeEncoding" or "RealtimePublicEncoding")
        {
            var item = _library.GetItemById(request.ItemId);
            if (item == null || !IsLiveFixture(item)) throw new ArgumentException("Synthetic source required.");
            var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId);
            if ((request.Action == "RealtimeEncoding") != (proof != null))
                throw new ArgumentException("Synthetic source authority class mismatch.");
            if (!RealtimeLiveHook)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
                var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                var patchType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var patch = Activator.CreateInstance(patchType, typeof(FixtureService).GetMethod(nameof(RealtimeLiveEncoding), Any)!)!;
                patchType.GetField("priority")!.SetValue(patch, 1000);
                var native = Native("Emby.Server.MediaEncoding.Api.BaseStreamingService").GetMethod("StartFfMpeg", Any)!;
                const string baseline = "78A0F215AE8780E9DBA1A6BC848D84E3190AF50DD91CF32034A5C5CAE13D1557";
                const string linux4100040 = "5B4C35E65ABB264358EA14BA75C3BFB59C3B3F5D388EA818D1BDDC84F9D4545B";
                var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(native.GetMethodBody()!.GetILAsByteArray()!));
                // The older Linux method is accepted only with the production
                // assembly and exact method signature checks from the D audit.
                if (actual != baseline && (!OperatingSystem.IsLinux() || actual != linux4100040
                    || Production("PersonalYouTubeNativeContractHash").GetMethod("Canonical", Any)!
                        .Invoke(null, new object[] { native }) as string != baseline))
                    throw new InvalidOperationException("Unsupported encoding timing fixture.");
                harmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(Activator.CreateInstance(harmonyType, "followup-b.live-encoding-rate"), new object?[] { native, patch, null, null, null });
                RealtimeLiveHook = true;
            }
            RealtimeLiveSources["b-native-live-" + request.ItemId] = true;
            return new { RealtimeInputConfigured = true, ActualNativeEncoder = true };
        }
        if (request.Action is "RemoveLookupGuard" or "RestoreLookupGuard")
        {
            var gate = Production("PersonalYouTubeLiveGate");
            var harmonyAssembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
            var harmonyType = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
            var harmony = Activator.CreateInstance(harmonyType, "emby.youtubeplugin.personal-live")!;
            if (request.Action == "RemoveLookupGuard")
            {
                if (RemovedLiveLookup != null) throw new InvalidOperationException("Lookup guard already removed.");
                var hooks = ((System.Collections.IEnumerable)gate.GetField("Hooks", Any)!.GetValue(null)!).Cast<object>();
                var hook = hooks.First(value => ((MethodInfo)value.GetType().GetField("Item2")!.GetValue(value)!).Name == "BeforeStreamLookup");
                RemovedLiveLookup = (MethodInfo)hook.GetType().GetField("Item1")!.GetValue(hook)!;
                RemovedLiveCallback = (MethodInfo)hook.GetType().GetField("Item2")!.GetValue(hook)!;
                harmonyType.GetMethods().Single(m => m.Name == "Unpatch" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType == typeof(MethodInfo))
                    .Invoke(harmony, new object[] { RemovedLiveLookup, RemovedLiveCallback });
            }
            else
            {
                if (RemovedLiveLookup == null) throw new InvalidOperationException("No removed lookup guard.");
                var patchType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var patch = Activator.CreateInstance(patchType, RemovedLiveCallback)!;
                patchType.GetField("priority")!.SetValue(patch, 800);
                harmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(harmony, new object?[] { RemovedLiveLookup, patch, null, null, null });
                RemovedLiveLookup = RemovedLiveCallback = null;
            }
            return Get(new LiveGateRequest());
        }
        if (request.Action != "Attach") throw new ArgumentException("Unknown live fixture action.");
        var manager = ResolveNative(typeof(IMediaSourceManager)); var type = manager.GetType();
        var providers = (IMediaSourceProvider[])type.GetField("_providers", Any)!.GetValue(manager)!;
        if (LiveProvider == null)
        {
            LiveProviderState = new BFileProviderState(_library, IsLiveFixture);
            LiveProvider = DispatchProxy.Create<IMediaSourceProvider, BFileProvider>();
            ((BFileProvider)(object)LiveProvider).State = LiveProviderState;
        }
        if (!providers.Any(provider => ReferenceEquals(provider, LiveProvider)))
            type.GetMethod("AddParts", Any)!.Invoke(manager, new object[] { providers.Append(LiveProvider).ToArray() });
        return new { Attached = true, NativeProviderType = LiveProvider.GetType().FullName };
    }
    public object Delete(LiveFixtureRequest request)
    {
        var manager = ResolveNative(typeof(IMediaSourceManager)); var type = manager.GetType();
        var providers = (IMediaSourceProvider[])type.GetField("_providers", Any)!.GetValue(manager)!;
        type.GetMethod("AddParts", Any)!.Invoke(manager, new object[] { providers.Where(provider => !ReferenceEquals(provider, LiveProvider)).ToArray() });
        return new { Removed = true };
    }
    public object Get(LiveFixtureRequest request)
    {
        if (request.Action == "EncodingState")
        {
            var gate = Production("PersonalYouTubeLiveGate");
            var leases = ((System.Collections.IEnumerable)gate.GetField("Leases", Any)!.GetValue(null)!).Cast<object>()
                .Select(value => Get(value, "Value")!).Where(lease => (long)Get(lease.GetType().GetField("Source", Any)!.GetValue(lease), "SourceId")! == request.ItemId);
            var active = 0; var frozen = true;
            foreach (var lease in leases)
            {
                var conversions = ((System.Collections.IEnumerable)lease.GetType().GetField("Conversions", Any)!.GetValue(lease)!).Cast<object>().Select(value => Get(value, "Value")!);
                foreach (var conversion in conversions)
                {
                    var job = conversion.GetType().GetField("NativeJob", Any)!.GetValue(conversion);
                    if (job == null || Get(Get(job, "EncodingRunner"), "IsRunning") is not true) continue;
                    active++;
                    var input = lease.GetType().GetField("Input", Any)!.GetValue(lease)!;
                    var media = Get(job, "MediaSource") as MediaSourceInfo;
                    frozen &= media?.Path == Get(input, "NativePath") as string
                        && Get(job, "Path") as string == conversion.GetType().GetField("Path", Any)!.GetValue(conversion) as string;
                }
            }
            return new { ActiveNativeEncoders = active, FrozenInputsAndOwnedOutputs = frozen };
        }
        if (request.Action == "PublicSource")
        {
            var item = _library.GetItemById(request.ItemId);
            if (item == null || !IsLiveFixture(item)
                || Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", request.ItemId) != null)
                throw new ArgumentException("Owned public fixture source required.");
            var manager = ResolveNative(typeof(IMediaSourceManager));
            var method = manager.GetType().GetMethods(Any).Single(m => m.Name == "GetDynamicMediaSources" && m.GetParameters().Length == 3);
            return ((Task<IEnumerable<MediaSourceInfo>>)method.Invoke(manager, new object[] { item, LiveProvider!, CancellationToken.None })!).GetAwaiter().GetResult().Single();
        }
        if (request.Action == "RawReferences")
        {
            var item = _library.GetItemById(request.ItemId);
            if (item == null || !IsLiveFixture(item)) throw new ArgumentException("Synthetic fixture source required.");
            var gate = Production("PersonalYouTubeLiveGate");
            var offers = ((System.Collections.IEnumerable)gate.GetField("Offers", Any)!.GetValue(null)!).Cast<object>().Select(entry => Get(entry, "Value")!).ToArray();
            var leases = ((System.Collections.IEnumerable)gate.GetField("Leases", Any)!.GetValue(null)!).Cast<object>().Select(entry => Get(entry, "Value")!).ToArray();
            var offer = offers.FirstOrDefault(value => (long?)Get(Get(value, "Source"), "SourceId") == request.ItemId);
            var lease = leases.FirstOrDefault(value => (long?)Get(value.GetType().GetField("Source", Any)!.GetValue(value), "SourceId") == request.ItemId);
            // Only synthetic references are returned to the in-memory harness.
            // The driver never persists or prints these raw values.
            return new { NativeOpenToken = Get(offer, "NativeToken") as string,
                NativeLiveId = lease?.GetType().GetField("RawId", Any)?.GetValue(lease) as string };
        }
        return new { ProviderOpenCalls = LiveProviderState?.Opens.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            ProviderCloseCalls = LiveProviderState?.Closes.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            NativeProviders = LiveProvider == null ? 0 : 1 };
    }
    private static void RealtimeLiveEncoding(object __0)
    {
        if (Get(__0, "MediaSource") is MediaSourceInfo source && RealtimeLiveSources.ContainsKey(source.Id))
            __0.GetType().GetProperty("ReadInputAtNativeFramerate", Any)!.SetValue(__0, true);
    }
}
internal sealed class BFileProviderState
{
    private readonly ILibraryManager _library;
    private readonly Func<BaseItem, bool> _fixture;
    internal readonly ConcurrentDictionary<long, int> Opens = new(), Closes = new();
    internal BFileProviderState(ILibraryManager library, Func<BaseItem, bool> fixture) { _library = library; _fixture = fixture; }
    private static MediaSourceInfo Source(BaseItem item) => new() {
        Id = "b-native-live-" + item.InternalId, Name = "B native file provider", Path = item.Path, Protocol = MediaProtocol.File,
        Container = "mp4", SupportsDirectPlay = true, SupportsDirectStream = true, SupportsTranscoding = true,
        RequiresOpening = true, RequiresClosing = true, OpenToken = item.InternalId.ToString(), MediaStreams = ((Video)item).GetMediaStreams(),
        RunTimeTicks = item.RunTimeTicks, Size = new FileInfo(item.Path).Length
    };
    internal Task<List<MediaSourceInfo>> Sources(BaseItem item) => Task.FromResult(_fixture(item) ? new List<MediaSourceInfo> { Source(item) } : new());
    internal Task<ILiveStream> Open(string token, string consumer, List<ILiveStream> streams, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!long.TryParse(token, out var id)) throw new ArgumentException("Invalid fixture provider token.");
        var item = _library.GetItemById(id);
        if (item == null || !_fixture(item)) throw new ArgumentException("Synthetic live source required.");
        Opens.AddOrUpdate(id, 1, (_, count) => count + 1);
        var shared = streams.FirstOrDefault(stream => stream.MediaSource.Id == "b-native-live-" + id);
        if (shared != null) { typeof(ILiveStream).GetMethod("AddConsumer")!.Invoke(shared, new object[] { consumer }); return Task.FromResult(shared); }
        var result = DispatchProxy.Create<ILiveStream, BFileStream>();
        var fixture = (BFileStream)(object)result; fixture.Source = Source(item); fixture.Source.LiveStreamId = "b-native-stream-" + Guid.NewGuid().ToString("N");
        fixture.SourceId = id; fixture.State = this;
        typeof(ILiveStream).GetMethod("AddConsumer")!.Invoke(result, new object[] { consumer });
        return Task.FromResult(result);
    }
}
public class BFileProvider : DispatchProxy
{
    internal BFileProviderState State = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch {
        "GetMediaSources" => State.Sources((BaseItem)args![0]!),
        "OpenMediaSource" when args!.Length == 4 => State.Open((string)args[0]!, (string)args[1]!, (List<ILiveStream>)args[2]!, (CancellationToken)args[3]!),
        _ => throw new NotSupportedException("Only installed native file-provider contracts are supported.")
    };
}
public class BFileStream : DispatchProxy
{
    internal BFileProviderState State = null!;
    internal long SourceId;
    internal MediaSourceInfo Source = null!;
    private readonly string _unique = Guid.NewGuid().ToString("N");
    private readonly DateTimeOffset _opened = DateTimeOffset.UtcNow;
    private readonly HashSet<string> _consumers = new(StringComparer.Ordinal);
    private string _original = "";
    private bool _closed;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        lock (_consumers)
        {
            switch (method?.Name)
            {
                case "get_MediaSource": return Source;
                case "set_MediaSource": Source = (MediaSourceInfo)args![0]!; return null;
                case "get_OriginalStreamId": return _original;
                case "set_OriginalStreamId": _original = (string)args![0]!; return null;
                case "get_UniqueId": return _unique;
                case "get_DateOpened": return _opened;
                case "get_TunerHostId": return "";
                case "get_EnableStreamSharing": return true;
                case "get_SupportsCopyTo": return false;
                case "get_ConsumerCount": return _consumers.Count;
                case "AddConsumer": _consumers.Add((string)args![0]!); return null;
                case "RemoveConsumer": _consumers.Remove((string)args![0]!); return null;
                case "Open": return Task.CompletedTask;
                case "CopyToAsync": return CopyTo(args!);
                case "Close":
                    if (!_closed) { State.Closes.AddOrUpdate(SourceId, 1, (_, count) => count + 1); _closed = true; }
                    _consumers.Clear(); return Task.CompletedTask;
                default: throw new NotSupportedException("Unsupported native file-stream member.");
            }
        }
    }
    private async Task CopyTo(object?[] arguments)
    {
        var target = arguments[0] as Stream ?? (Stream)arguments[0]!.GetType().GetMethod("AsStream", new[] { typeof(bool) })!.Invoke(arguments[0], new object[] { true })!;
        var cancel = (CancellationToken)arguments[^1]!;
        using var input = new FileStream(Source.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        await input.CopyToAsync(target, 65536, cancel).ConfigureAwait(false);
        await target.FlushAsync(cancel).ConfigureAwait(false);
    }
}
