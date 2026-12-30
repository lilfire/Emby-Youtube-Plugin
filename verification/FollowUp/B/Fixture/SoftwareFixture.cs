using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

// Test infrastructure only. The hidden native hardware task ignores saved
// triggers on restart. Suppress its crashing host GPU probe in explicitly
// marked disposable software-encoding fixtures; do not alter any media reader.
internal static class SoftwareFixture
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const string Owner = "followup-b.software-fixture";
    private static Type? HarmonyType;
    private static MethodInfo? NativeExecute;
    private static long Skipped;
    private static long UpdatesSkipped;
    private static readonly List<MethodInfo> UpdateMethods = new();
    private static bool Configured;
    private static string Error = "";
    private static readonly SemaphoreSlim Initialization = new(1, 1);
    private static object? Manager;
    private static bool CodecsReady;
    internal static void Install(IApplicationPaths paths)
    {
        Configured = File.Exists(Path.Combine(paths.ProgramDataPath, "data", "followup-b-software-only.fixture"));
        if (!Configured) return;
        try
        {
            var plugin = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Emby.YouTubePlugin");
            var harmony = (Assembly)plugin.GetType("Emby.YouTubePlugin.EmbeddedDependencyLoader", true)!
                .GetMethod("LoadHarmonyAssembly", All)!.Invoke(null, null)!;
            HarmonyType = harmony.GetType("HarmonyLib.Harmony", true)!;
            var native = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Emby.Server.MediaEncoding.Codecs.HardwareDetectionScheduledTask")).Single(t => t != null)!;
            NativeExecute = native.GetMethods(All).Single(m => m.Name == "Execute" && m.GetParameters().Length == 2);
            if (Convert.ToHexString(SHA256.HashData(NativeExecute.GetMethodBody()!.GetILAsByteArray()!))
                != "6261DF9B4510E12769FAC83991230DF69A5858430436D9B16B5C7ADBFD5F366D") throw new InvalidOperationException();
            var patch = Activator.CreateInstance(harmony.GetType("HarmonyLib.HarmonyMethod", true)!, typeof(SoftwareFixture).GetMethod(nameof(BeforeExecute), All)!)!;
            HarmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(Activator.CreateInstance(HarmonyType, Owner), new object?[] { NativeExecute, patch, null, null, null });
            // Pin the disposable server's native dependencies across restart.
            // EnableAutoUpdate=false does not stop PluginUpdateTask. Updating
            // DLNA on disk mid-run changes the audited native contract at boot.
            foreach (var contract in new[] {
                (Name: "PluginUpdateTask", Hash: "A5EBF0EBF520CECB53D2A67202366BEDF21237D334996DEF453DB398ABB023E0",
                    Linux4103: "D09B1E69326ECFC7EE52AEDB005B0944BE83A338DDCCFF4CC87E5DBE0B55D2B4"),
                (Name: "SystemUpdateTask", Hash: "D5EEB7D573BD1530FAF555B6CF206BB74DA006ED14C036CF2603BB83F3CFBDAA",
                    Linux4103: "72E00C288FB0E12E146755B1D8675A4C762332A66E2F2FD614202AE3BC1E1C33") })
            {
                var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(
                    "Emby.Server.Implementations.ScheduledTasks." + contract.Name)).Single(t => t != null)!;
                var execute = type.GetMethods(All).Single(m => m.Name == "Execute" && m.GetParameters().Length == 3);
                var hash = Convert.ToHexString(SHA256.HashData(execute.GetMethodBody()!.GetILAsByteArray()!));
                if (execute.ReturnType != typeof(Task) || (hash != contract.Hash && !(OperatingSystem.IsLinux()
                    && hash == contract.Linux4103 && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(type.Assembly.Location)))
                    == "EA6334BF747B5DC3E96B6BF49BD47ACE8DA1367C3F3B90FBA9D6AFA4882E72A8")))
                    throw new InvalidOperationException("Unsupported native fixture update task.");
                var updatePatch = Activator.CreateInstance(harmony.GetType("HarmonyLib.HarmonyMethod", true)!, typeof(SoftwareFixture).GetMethod(nameof(BeforeUpdate), All)!)!;
                HarmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                    .Invoke(Activator.CreateInstance(HarmonyType, Owner), new object?[] { execute, updatePatch, null, null, null });
                UpdateMethods.Add(execute);
            }
        }
        catch (Exception error) { Error = error.GetBaseException().GetType().Name; }
    }
    private static bool BeforeExecute(object __instance, ref Task __result)
    {
        Interlocked.Increment(ref Skipped);
        __result = InitializeSoftware(__instance.GetType().GetField("ffmpegManager", All)!.GetValue(__instance)!,
            __instance.GetType().GetField("codecManager", All)!.GetValue(__instance)!,
            __instance.GetType().GetField("appHost", All)!.GetValue(__instance)!);
        return false;
    }
    private static bool BeforeUpdate(ref Task __result)
    {
        Interlocked.Increment(ref UpdatesSkipped);
        __result = Task.CompletedTask;
        return false;
    }
    internal static async Task InitializeSoftware(object manager, object codecs, object host)
    {
        if (!Configured) throw new InvalidOperationException("Marked software fixture required.");
        await Initialization.WaitAsync().ConfigureAwait(false);
        try
        {
            Manager = manager;
            var method = manager.GetType().GetMethod("Initialize", All, null, Type.EmptyTypes, null)!;
            if (Convert.ToHexString(SHA256.HashData(method.GetMethodBody()!.GetILAsByteArray()!))
                != "5DB91F2A6922FDE27F6316533D507696A49CC022BB3ABF1BEC62788C6BF56773") throw new InvalidOperationException("Unsupported software initialization.");
            // This native method runs ffmpeg's version/decoder/encoder/filter
            // capability listing. It does not call the GPU codec-manager probe.
            await ((Task)method.Invoke(manager, null)!).ConfigureAwait(false);
            if (manager.GetType().GetProperty("FfmpegCapabilities", All)!.GetValue(manager) == null)
                throw new InvalidOperationException("Native FFmpeg capabilities unavailable.");
            if (!CodecsReady)
            {
                var providers = (System.Collections.IEnumerable)host.GetType().GetProperty("CodecProviders", All)!.GetValue(host)!;
                var software = providers.Cast<object>().Single(p => p.GetType().FullName == "Emby.Server.MediaEncoding.Codecs.Implementations.Software.SoftwareCodecProvider");
                var contract = software.GetType().GetInterfaces().Single(t => t.FullName == "MediaBrowser.Controller.Codecs.ICodecProvider");
                var selected = Array.CreateInstance(contract, 1); selected.SetValue(software, 0);
                var init = codecs.GetType().GetMethods(All).Single(m => m.Name == "Init" && m.GetParameters().Length == 1);
                if (Convert.ToHexString(SHA256.HashData(init.GetMethodBody()!.GetILAsByteArray()!))
                    != "B1F8CC9CB043FF0210319E2ACD9D16A4666ED2DF1F265A360EB63EB6F3F151DA") throw new InvalidOperationException("Unsupported software codec initialization.");
                await ((Task)init.Invoke(codecs, new object[] { selected })!).ConfigureAwait(false);
                CodecsReady = (bool)codecs.GetType().GetProperty("IsInitializationCompleted", All)!.GetValue(codecs)!;
                if (!CodecsReady) throw new InvalidOperationException("Native software codecs unavailable.");
            }
        }
        finally { Initialization.Release(); }
    }
    internal static object Snapshot()
    {
        var info = NativeExecute == null ? null : HarmonyType!.GetMethod("GetPatchInfo")!.Invoke(null, new object[] { NativeExecute });
        var installed = info?.GetType().GetField("Prefixes")!.GetValue(info) is System.Collections.IEnumerable entries
            && entries.Cast<object>().Any(p => (string?)p.GetType().GetField("owner")!.GetValue(p) == Owner
                && (MethodInfo?)p.GetType().GetProperty("PatchMethod")!.GetValue(p) == typeof(SoftwareFixture).GetMethod(nameof(BeforeExecute), All));
        var updatesPinned = UpdateMethods.Count == 2 && UpdateMethods.All(method => {
            var updateInfo = HarmonyType!.GetMethod("GetPatchInfo")!.Invoke(null, new object[] { method });
            return updateInfo?.GetType().GetField("Prefixes")!.GetValue(updateInfo) is System.Collections.IEnumerable prefixes
                && prefixes.Cast<object>().Any(p => (string?)p.GetType().GetField("owner")!.GetValue(p) == Owner
                    && (MethodInfo?)p.GetType().GetProperty("PatchMethod")!.GetValue(p) == typeof(SoftwareFixture).GetMethod(nameof(BeforeUpdate), All));
        });
        return new { Configured, Installed = installed && updatesPinned, Error, HardwareExecutionsSkipped = Interlocked.Read(ref Skipped),
            NativeUpdateTasksPinned = updatesPinned, NativeUpdatesSkipped = Interlocked.Read(ref UpdatesSkipped),
            NativeSoftwareCapabilitiesReady = Manager?.GetType().GetProperty("FfmpegCapabilities", All)?.GetValue(Manager) != null,
            NativeSoftwareCodecsReady = CodecsReady };
    }
}

[Route("/FollowUpB/SoftwareFixture", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class SoftwareFixtureRequest : IReturn<object> { }
public sealed partial class FixtureService
{
    public object Get(SoftwareFixtureRequest request) => SoftwareFixture.Snapshot();
    public async Task<object> Post(SoftwareFixtureRequest request)
    {
        await SoftwareFixture.InitializeSoftware(ResolveNative(typeof(MediaBrowser.Controller.MediaEncoding.IFfmpegManager)),
            ResolveNative(Native("Emby.Server.MediaEncoding.Codecs.Common.Interfaces.ICodecManager")),
            ResolveNative(typeof(MediaBrowser.Controller.IServerApplicationHost))).ConfigureAwait(false);
        return SoftwareFixture.Snapshot();
    }
}
