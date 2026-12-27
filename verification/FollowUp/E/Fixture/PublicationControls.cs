using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpE/PublicationControl", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class EPublicationControl : IReturn<object>
{
    public string Control { get; set; } = "";
    public bool BeforeWorker { get; set; }
}

public sealed partial class FixtureService
{
    // This fixture is loaded only in a disposable, marker-checked server.
    // Remove one actual production patch during the D publisher pause, never
    // a substitute implementation of a native method or an access decision.
    public object Post(EPublicationControl request)
    {
        var marker = Path.Combine(_paths.DataPath, "followup-e.fixture");
        var paused = Volatile.Read(ref Reached) == 1 && TimingPhase == "Indexed";
        if (!File.Exists(marker) || File.ReadAllText(marker) != "isolated-e"
            || (request.BeforeWorker ? RefreshJobs != null :
                RefreshJobs == null || !paused && !(bool)Get(DRefreshBoundary.Snapshot(), "Active")!))
            throw new InvalidOperationException("An isolated paused E job is required.");
        var (type, owner) = request.Control switch
        {
            "creation" => ("PersonalYouTubeNativeCreationHook", "emby.youtubeplugin.personal-native-creation"),
            "references" => ("PersonalYouTubeServiceReferenceGate", "emby.youtubeplugin.personal-service-reference"),
            "lists" => ("PersonalYouTubeItemListGate", "emby.youtubeplugin.personal-item-list"),
            "writer" => ("PersonalYouTubeNativeSourceBarrier", "emby.youtubeplugin.private-source-barrier"),
            _ => throw new ArgumentException("Unsupported control.")
        };
        bool Installed() => (bool)Get(Production(type).GetMethod("Snapshot", Any)!.Invoke(null, null)!, "Installed")!;
        if (!Installed()) throw new InvalidOperationException("Control missing before test.");
        var harmony = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony")
            .GetType("HarmonyLib.Harmony", true)!;
        var instance = Activator.CreateInstance(harmony, owner)!;
        var methods = (IEnumerable<MethodBase>)harmony.GetMethod("GetAllPatchedMethods", Any)!.Invoke(null, null)!;
        foreach (var method in methods)
        {
            var info = harmony.GetMethod("GetPatchInfo", Any)!.Invoke(null, new object[] { method });
            if (info == null) continue;
            var prefixes = (System.Collections.IEnumerable)info.GetType().GetField("Prefixes")!.GetValue(info)!;
            var patch = prefixes.Cast<object>().FirstOrDefault(p => (string?)p.GetType().GetField("owner")!.GetValue(p) == owner);
            if (patch == null) continue;
            var callback = (MethodInfo)patch.GetType().GetProperty("PatchMethod")!.GetValue(patch)!;
            harmony.GetMethod("Unpatch", new[] { typeof(MethodBase), typeof(MethodInfo) })!
                .Invoke(instance, new object[] { method, callback });
            var detected = !Installed();
            if (paused) ResumeTiming.Set();
            return new { Detected = detected };
        }
        throw new InvalidOperationException("No matching production prefix.");
    }
}
