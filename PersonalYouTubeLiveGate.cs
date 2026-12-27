using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Serialization;

namespace Emby.YouTubePlugin;

internal static partial class PersonalYouTubeLiveGate
{
    private static readonly object Installation = new();
    private static MethodInfo? DynamicSources, ProviderLookup, NativeClose, NativeOpen;
    private static Type Native(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name)).Single(type => type != null)!;
    private static string Hash(MethodInfo method) => PersonalYouTubeNativeContractHash.Canonical(method);
    internal static void Install(ILibraryManager library, IAuthorizationContext authorization, string directory, IHttpResultFactory results)
    {
        lock (Installation)
        {
            if (_installed) return;
            var stage = "Services";
            try
            {
                _library = library; _authorization = authorization; _directory = Path.GetFullPath(directory); _results = results;
                _users = Plugin.ResolveService<IUserManager>() ?? throw Missing();
                _sessions = Plugin.ResolveService<ISessionManager>() ?? throw Missing();
                _sessionContext = Plugin.ResolveService<ISessionContext>() ?? throw Missing();
                _json = Plugin.ResolveService<IJsonSerializer>() ?? throw Missing();
                _manager = Plugin.ResolveService<IMediaSourceManager>() ?? throw Missing();
                _access = new(directory, library); _bindings = new(directory); _originals = new(directory); _journal = new(directory);
                _history = new(directory); _ = _history.Count;
                _ledger = new(Path.Combine(directory, "live-provenance"), _journal.InternalCacheRoots()[1]);
                var old = _ledger.Read(); _sequence = old.Select(entry => entry.Identity.JobItemId).DefaultIfEmpty().Max();
                _ledger.Revoke(_ => true);
                foreach (var entry in _ledger.Read().Where(entry => entry.State != "Purged"))
                { if (_ledger.Purge(entry.Identity.JobItemId)) Interlocked.Increment(ref _recovered); }
                var manager = _manager.GetType();
                stage = "ProviderLookup";
                if (manager.FullName != "Emby.Server.Implementations.Library.MediaSourceManager") throw Missing();
                DynamicSources = manager.GetMethods(All).Single(method => method.Name == "GetDynamicMediaSources" && method.GetParameters().Length == 5);
                ProviderLookup = manager.GetMethod("GetProvider", All)!;
                if (Hash(DynamicSources) != "FBC1B1369BEBE6783FF2431E0AC138324AFAF958F9DABF21A54F2D103D7CCD24"
                    || Hash(ProviderLookup) != "3D9B4EB63C7D384FC378B2DDF9044B9FD4CD10E2384D18AF7A362D1447E33F5B") throw Missing();
                var harmonyAssembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
                _harmony = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
                var harmony = Activator.CreateInstance(_harmony, Owner)!;
                var patchType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                void Hook(MethodInfo native, string hash, string callbackName, string kind)
                {
                    stage = callbackName;
                    if (Hash(native) != hash) throw Missing();
                    var callback = typeof(PersonalYouTubeLiveGate).GetMethod(callbackName, All)!;
                    var patch = Activator.CreateInstance(patchType, callback)!;
                    patchType.GetField("priority")!.SetValue(patch, 800);
                    var arguments = new object?[] { native, null, null, null, null };
                    arguments[kind == "Prefixes" ? 1 : kind == "Postfixes" ? 2 : kind == "Transpilers" ? 3 : 4] = patch;
                    _harmony!.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5).Invoke(harmony, arguments);
                    Hooks.Add((native, callback, kind));
                }
                var dynamic = manager.GetMethods(All).Single(method => method.Name == "GetDynamicMediaSources" && method.GetParameters().Length == 3);
                const string dynamicHash = "832907085153B647560E923D150A199C3AFDBD7F6AEF4717F1861B2867591BCC";
                Hook(dynamic, dynamicHash, nameof(BeforeDynamic), "Prefixes");
                Hook(dynamic, dynamicHash, nameof(AfterDynamic), "Postfixes");
                var playback = Native("Emby.Server.MediaEncoding.Api.MediaInfoService").GetMethods(All)
                    .Single(method => method.Name == "GetPlaybackInfo" && method.GetParameters().Length == 8);
                Hook(playback, "134266A45BF57C2F425D4B55DB35CF7FC93885F2C4E84AD93050EBDCA49811C8", nameof(AfterPlayback), "Postfixes");
                var streamState = Native("Emby.Server.MediaEncoding.Api.BaseStreamingService").GetMethods(All)
                    .Single(method => method.Name == "GetState" && method.GetParameters().Length == 5);
                const string stateHash = "19B8E54FD273D101F02FE2C82345FABBEFD0232ED5A33E011A6F9BF93E2F3784";
                Hook(streamState, stateHash, nameof(PrepareAdaptiveVideo), "Prefixes");
                Hook(streamState, stateHash, nameof(AfterStreamState), "Postfixes");
                var startConversion = Native("Emby.Server.MediaEncoding.Api.BaseStreamingService").GetMethod("StartFfMpeg", All)!;
                const string startHash = "78A0F215AE8780E9DBA1A6BC848D84E3190AF50DD91CF32034A5C5CAE13D1557";
                Hook(startConversion, startHash, nameof(BeforeConversion), "Prefixes");
                Hook(startConversion, startHash, nameof(AfterConversionStart), "Postfixes");
                Hook(Native("Emby.Server.MediaEncoding.Api.Hls.BaseHlsService").GetMethod("GetLivePlaylistText", All)!,
                    "5D9A146F20061FB15748419C0CBBABB15ECAD5EAC05B3298A41476FDDB52E8A1", nameof(CaptureLivePlaylist), "Prefixes");
                Hook(Native("Emby.Server.MediaEncoding.Api.Hls.BaseHlsService").GetMethod("WaitForMinimumSegmentCount", All)!,
                    "E40D892A12B70D12FA97651327EB4CC3B8D9E3A8241DDDD4962DD318C08CA72A", nameof(BeforeFiniteHlsWait), "Prefixes");
                Hook(results.GetType().GetMethod("GetProgressiveStreamWriterResult")!,
                    "2A35A7D15C277D20F837D00C446B3362A7E0058D24C4F52473023816594278D0", nameof(CaptureProgressiveOptions), "Prefixes");
                var encoding = Native("Emby.Server.MediaEncoding.Api.EncodingManager");
                _encodingManager = typeof(Plugin).GetMethod("ResolveService", All)!.MakeGenericMethod(encoding).Invoke(null, new object?[] { null }) ?? throw Missing();
                _killConversion = encoding.GetMethod("KillTranscodingJob", All)!;
                if (Hash(_killConversion) != "ACA8EB3892056A3A3773AD4C62AC103319072B9DA5364CCD005BF9CF4F3D31DE") throw Missing();
                var open = manager.GetMethods(All).Single(method => method.Name == "OpenLiveStreamInternal2");
                NativeOpen = open;
                Hook(open, "5FC8A2B70FDDA3EFFA3F47BAB3A2D8CDBF2CD47D62F4FF6606873BA8FAD6537B", nameof(BeforeNativeOpen), "Prefixes");
                var move = open.GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType.GetMethod("MoveNext", All)!;
                if (!PersonalYouTubeNativeContractHash.Matches(Hash(move), "9666CE009312FA4A7B8348B62919B81BB00AE49473EC6967F97F9E487AEE6C53")) throw Missing();
                var adapterAssembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(assembly => assembly.GetName().Name == "PersonalYouTubeEventAdapter");
                if (adapterAssembly == null)
                {
                    using var stream = typeof(PersonalYouTubeLiveGate).Assembly.GetManifestResourceStream("Emby.YouTubePlugin.Embedded.PersonalYouTubeEventAdapter.dll")!;
                    adapterAssembly = AssemblyLoadContext.Default.LoadFromStream(stream);
                }
                var adapter = adapterAssembly.GetType("Emby.YouTubePlugin.RuntimeAdapters.EventAdapter", true)!;
                stage = "ProviderAdapter";
                adapter.GetField("LiveRedirect")!.SetValue(null, (Func<MethodInfo, MethodInfo?>)RedirectLive);
                var transpiler = adapter.GetMethod("Transpile")!;
                var adapterPatch = Activator.CreateInstance(patchType, transpiler)!;
                _harmony.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
                    .Invoke(harmony, new object?[] { move, null, null, adapterPatch, null });
                Hooks.Add((move, transpiler, "Transpilers"));
                stage = "AudioHlsAdapter";
                var command = Native("Emby.Server.MediaEncoding.Encoder.TranscodingCommandBuilder")
                    .GetMethod("HlsGetCommandLineArguments", All)!;
                if (Hash(command) != "58648B109E1EDF814888AA5037E6787DD6DD6FF9BA5FA55426B9A48942AEA964") throw Missing();
                var audio = adapterAssembly.GetType("Emby.YouTubePlugin.RuntimeAdapters.AudioHlsAdapter", true)!;
                audio.GetField("PrivateAudio")!.SetValue(null, (Func<object, bool>)IsPrivateAudioHls);
                var guard = audio.GetMethod("GuardAudio")!;
                var guardPatch = Activator.CreateInstance(patchType, guard)!;
                _harmony.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
                    .Invoke(harmony, new object?[] { command, null, null, guardPatch, null });
                Hooks.Add((command, guard, "Transpilers"));
                var add = manager.GetMethod("AddOrUpdateStream", All)!;
                const string addHash = "7F85D0E32E261CC841A3880F2687FBFCB0F7148BDF89C1E6D141219499DF0AD1";
                Hook(add, addHash, nameof(BeforeRegister), "Prefixes");
                Hook(add, addHash, nameof(AfterRegister), "Postfixes");
                Hook(add, addHash, nameof(RegisterFailed), "Finalizers");
                Hook(manager.GetMethod("GetLiveStreamMediaSource", All)!, "9CDF32795E4B5E422E142177D67364DE954A75909CF8E267DE10548B21A3D5A6", nameof(BeforeNativeInfo), "Prefixes");
                foreach (var contract in new[] {
                    (Name: "GetLiveStreamInfo", Hash: "7A30EDF3D8F16C5961D3F3172B5D2CF64EB4DC98E52CDC0125F33FA1160AC7F8"),
                    (Name: "GetLiveStreamInfoByUniqueId", Hash: "1E1AD7054577F1F0A1044F4D2CF0EE245CFF7D867B1FDED7E3E6212110E09D7F") })
                {
                    var lookup = manager.GetMethod(contract.Name, All)!;
                    Hook(lookup, contract.Hash, nameof(BeforeStreamLookup), "Prefixes");
                    Hook(lookup, contract.Hash, nameof(AfterStreamLookup), "Postfixes");
                }
                NativeClose = manager.GetMethods(All).Single(method => method.Name == "CloseLiveStream" && method.GetParameters().Length == 2);
                Hook(NativeClose,
                    "C3F52BF74A127AE9D85661BCE484721A107B83C5BDFB63AAA21E9CADC8DBBD91", nameof(BeforeNativeClose), "Prefixes");
                _installed = true; _error = "";
                if (!Snapshot().Installed) throw Missing();
                _timer = new Timer(Sweep, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
            }
            catch (Exception error) { _installed = false; _error = "UnsupportedLiveContract:" + stage + ":" + error.GetBaseException().GetType().Name; }
        }
    }
}
