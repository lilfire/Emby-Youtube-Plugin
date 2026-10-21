using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpB/LivePause", "POST")]
[Authenticated(Roles = "Admin")]
public sealed class LivePauseRequest : IReturn<object>
{
    public string Action { get; set; } = "";
    public string OwnerUserId { get; set; } = "";
}

// Timing only: stop the actual bounded reader before its next authority check.
// No access decision, byte content or native result is changed by this fixture.
public sealed partial class FixtureService
{
    private static readonly object LivePauseLock = new();
    private static readonly ManualResetEventSlim LiveRelease = new(true);
    private static Guid LivePauseOwner;
    private static bool LivePauseInstalled, LivePaused, LiveTimedOut;
    private static long LivePausePosition;
    public object Post(LivePauseRequest request)
    {
        lock (LivePauseLock)
        {
            if (request.Action == "Arm")
            {
                var user = _users.GetUserById(request.OwnerUserId);
                if (user?.Name.StartsWith("native-privacy-fixture-", StringComparison.Ordinal) != true || user.Policy.IsAdministrator)
                    throw new ArgumentException("Synthetic owner required.");
                if (!LiveRelease.IsSet || LivePaused) throw new InvalidOperationException("Reader probe already armed.");
                if (!LivePauseInstalled)
                {
                    var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
                    var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                    var patchType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                    var harmony = Activator.CreateInstance(harmonyType, "followup-b.live-read-pause")!;
                    var patch = Activator.CreateInstance(patchType, typeof(FixtureService).GetMethod(nameof(PauseLiveReader), Any)!)!;
                    var reader = Production("PersonalYouTubeLiveGate").GetNestedType("LiveReader", Any)!;
                    harmonyType.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                        .Invoke(harmony, new object?[] { reader.GetMethod("Check", Any)!, patch, null, null, null });
                    LivePauseInstalled = true;
                }
                LivePauseOwner = user.Id; LivePaused = LiveTimedOut = false; LivePausePosition = 0; LiveRelease.Reset();
            }
            else if (request.Action == "Release") LiveRelease.Set();
            else if (request.Action != "State") throw new ArgumentException("Unknown reader probe action.");
            return new { Installed = LivePauseInstalled, Paused = LivePaused, TimedOut = LiveTimedOut, Position = LivePausePosition, Released = LiveRelease.IsSet };
        }
    }
    private static void PauseLiveReader(object __instance)
    {
        lock (LivePauseLock)
        {
            if (LiveRelease.IsSet || LivePaused) return;
            var type = __instance.GetType();
            var position = (long)type.GetField("_position", Any)!.GetValue(__instance)!;
            var frame = type.GetField("_frame", Any)!.GetValue(__instance)!;
            var credential = frame.GetType().GetField("Credential", Any)!.GetValue(frame)!;
            if (position < 65536 || (Guid)credential.GetType().GetField("UserId", Any)!.GetValue(credential)! != LivePauseOwner) return;
            LivePaused = true; LivePausePosition = position;
        }
        var released = LiveRelease.Wait(TimeSpan.FromSeconds(25));
        lock (LivePauseLock) { LiveTimedOut |= !released; LivePaused = false; LiveRelease.Set(); }
    }
}
