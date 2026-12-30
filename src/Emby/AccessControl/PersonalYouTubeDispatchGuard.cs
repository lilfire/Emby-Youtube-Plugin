using System.Collections;
using System.Reflection;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.YouTubePlugin;

// A separate prefix on the audited dispatcher protects private native
// libraries even when installation of a sibling gate fails. Harmony runs
// void prefixes without ref/out arguments even if a prefix skips the body.
internal static class PersonalYouTubeDispatchGuard
{
    private const string Owner = "emby.youtubeplugin.personal-dispatch";
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private static Func<bool>? _verify;
    private static volatile bool _publicationProtectionRequired;
    private static volatile bool _ready;

    internal static void Install(IHttpServer server, string directory)
    {
        _ready = false;
        _publicationProtectionRequired = File.Exists(Path.Combine(directory, "publication-journal.required"))
            || Directory.Exists(Path.Combine(directory, "publication-owners"))
            || Directory.Exists(Path.Combine(directory, "media"));
        try
        {
            var controller = server.GetType().Assembly.GetType("Emby.Server.Implementations.Services.ServiceController", true)!;
            var execute = controller.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { server.GetType(), typeof(object), typeof(IRequest), typeof(Type) }, null)!;
            if (execute.ReturnType != typeof(Task<object>) || PersonalYouTubeNativeContractHash.Canonical(execute)
                != "8BA7FF537CD85A04E017952B69ED59468D65F557CCC3D62ACB14CBE24EF4F2CA") return;
            var assembly = EmbeddedDependencyLoader.LoadHarmonyAssembly()!;
            var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var method = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
            var before = typeof(PersonalYouTubeDispatchGuard).GetMethod(nameof(BeforeDispatch), Static)!;
            var prefix = Activator.CreateInstance(method, before)!;
            method.GetField("priority")!.SetValue(prefix, int.MaxValue);
            var instance = Activator.CreateInstance(harmony, Owner)!;
            harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(instance, new object?[] { execute, prefix, null, null, null });
            var info = harmony.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public)!;
            var lists = typeof(PersonalYouTubeItemListGate);
            var events = typeof(PersonalYouTubeEventGate);
            var references = typeof(PersonalYouTubeServiceReferenceGate);
            var expected = new Dictionary<string, MethodInfo[]> {
                ["Prefixes"] = new[] { before, lists.GetMethod("BeforeService", Static)!, references.GetMethod("BeforeExecute", Static)!, events.GetMethod("BeforeReceiverRequest", Static)! },
                ["Postfixes"] = new[] { lists.GetMethod("AfterService", Static)!, references.GetMethod("AfterExecute", Static)!, events.GetMethod("AfterReceiverRequest", Static)! },
                ["Finalizers"] = new[] { lists.GetMethod("ServiceFailed", Static)!, references.GetMethod("ExecuteFailed", Static)!, events.GetMethod("ReceiverRequestFailed", Static)! },
                ["Transpilers"] = Array.Empty<MethodInfo>()
            };
            _verify = () =>
            {
                var patches = info.Invoke(null, new object[] { execute })!;
                foreach (var pair in expected)
                {
                    var entries = (IEnumerable)patches.GetType().GetField(pair.Key)!.GetValue(patches)!;
                    var actual = entries.Cast<object>().Select(entry =>
                        (MethodInfo)entry.GetType().GetProperty("PatchMethod")!.GetValue(entry)!).ToArray();
                    if (actual.Length != pair.Value.Length || pair.Value.Except(actual).Any()) return false;
                }
                return true;
            };
        }
        catch (Exception) { _verify = null; }
    }

    internal static bool CompleteInstallation()
    {
        _ready = true;
        return Verified();
    }

    internal static bool Verified()
    {
        try { return _ready && _verify?.Invoke() == true; }
        catch (Exception) { return false; }
    }

    internal static void RequirePublicationProtection() => _publicationProtectionRequired = true;

    private static void BeforeDispatch(object __1)
    {
        // Keep administrator diagnostics and authenticated job state readable.
        // Other plugins are trusted and do not implement Emby's native DTOs.
        if (__1 is GetPersonalYouTubeServerStatus or GetPersonalYouTubeJob
            || __1.GetType().Assembly.GetName().Name?.StartsWith("Emby.", StringComparison.Ordinal) != true) return;
        if (!_publicationProtectionRequired && PersonalYouTubeJobs.Current?.Remote == null) return;
        if (!Verified() || _publicationProtectionRequired && (!PersonalYouTubeNativeCreationHook.Snapshot().Installed
            || !PersonalYouTubeItemListGate.Snapshot().Installed || !PersonalYouTubeServiceReferenceGate.Snapshot().Installed))
            throw new ResourceNotFoundException("Personal library controls unavailable.");
    }
}
