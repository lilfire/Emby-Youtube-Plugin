using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpB/ActivityPause", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class ActivityPauseRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string Stamp { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static readonly object ActivityPauseLock = new();
    private static readonly ManualResetEventSlim ActivityRelease = new(true);
    private static string ActivityStamp = "";
    private static bool ActivityPatchInstalled, ActivityPaused, ActivityProtected;
    public object Post(ActivityPauseRequest request)
    {
        if (!Guid.TryParse(request.Stamp, out _)) throw new ArgumentException("Fixture stamp required.");
        lock (ActivityPauseLock)
        {
            if (request.Action == "Arm")
            {
                if (ActivityPaused || !ActivityRelease.IsSet) throw new InvalidOperationException("Activity probe already armed.");
                if (!ActivityPatchInstalled)
                {
                    var harmonyAssembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
                    var harmonyType = harmonyAssembly.GetType("HarmonyLib.Harmony", true)!;
                    var patchType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                    var patch = Activator.CreateInstance(patchType, typeof(FixtureService).GetMethod(nameof(PauseActivityWriter), Any)!)!;
                    patchType.GetField("after")!.SetValue(patch, new[] { "emby.youtubeplugin.personal-global-output" });
                    var harmony = Activator.CreateInstance(harmonyType, "followup-b.activity-pause")!;
                    var native = Native("Emby.ActivityLog.Api.ActivityLogService").GetMethods(Any).Single(m => m.Name == "Get" && m.GetParameters().Length == 1);
                    harmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                        .Invoke(harmony, new object?[] { native, null, patch, null, null });
                    ActivityPatchInstalled = true;
                }
                ActivityStamp = request.Stamp; ActivityPaused = ActivityProtected = false; ActivityRelease.Reset();
            }
            else if (request.Stamp != ActivityStamp) throw new ArgumentException("Unknown activity probe.");
            else if (request.Action == "Release") ActivityRelease.Set();
            else if (request.Action != "State") throw new ArgumentException("Unknown activity action.");
            return new { Paused = ActivityPaused, ProtectedWriter = ActivityProtected, Released = ActivityRelease.IsSet };
        }
    }
    private static void PauseActivityWriter(object __instance, object __result)
    {
        var request = (IRequest)__instance.GetType().GetProperty("Request")!.GetValue(__instance)!;
        lock (ActivityPauseLock)
        {
            if (ActivityRelease.IsSet || request.Headers["X-B-Activity-Pause"] != ActivityStamp) return;
            ActivityProtected = __result.GetType().FullName == "Emby.Server.Implementations.HttpServer.StreamWriter";
            ActivityPaused = true;
        }
        if (!ActivityRelease.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Activity writer probe timed out.");
        lock (ActivityPauseLock) ActivityPaused = false;
    }
}
