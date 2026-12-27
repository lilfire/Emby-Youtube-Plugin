using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpE/JobTiming", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class EJobTiming : IReturn<object>
{
    public string Phase { get; set; } = "";
    public string OwnerUserId { get; set; } = "";
}

public sealed partial class FixtureService
{
    private static Guid TimingOwner;
    private static string TimingPhase = "";
    private static int Reached;
    private static readonly ManualResetEventSlim ResumeTiming = new(false);

    public object Get(EJobTiming request) => new { Reached = Volatile.Read(ref Reached) == 1 };

    public object Post(EJobTiming request)
    {
        var marker = Path.Combine(_paths.DataPath, "followup-e.fixture");
        var owner = _users.GetUserById(request.OwnerUserId);
        if (!File.Exists(marker) || File.ReadAllText(marker) != "isolated-e" ||
            RefreshJobs == null || owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator)
            throw new InvalidOperationException("Isolated E job required.");
        TimingOwner = owner.Id;
        TimingPhase = request.Phase;
        var (target, method, callback, prefix) = request.Phase switch
        {
            "Fetching" or "Queued" or "Buffering" => ("PersonalYouTubeJobs", "Update", nameof(AfterProgress), false),
            "Flush" => ("", "Flush", nameof(BeforeFlush), true),
            "Indexed" => ("PersonalYouTubeNativeBindings", "Register", nameof(AfterRegistration), false),
            "Download" => ("PersonalYouTubeVideoBuffer", "DownloadCommand", nameof(SlowLocalInput), false),
            "Ready" => ("PersonalYouTubeJobs", "Update", nameof(BeforeReady), true),
            "Cleaning" => ("PersonalYouTubeLifecycle", "DeleteMedia", nameof(BeforeDelete), true),
            _ => throw new ArgumentException("Invalid job phase.")
        };
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "0Harmony");
        var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
        var patch = Activator.CreateInstance(assembly.GetType("HarmonyLib.HarmonyMethod", true)!,
            typeof(FixtureService).GetMethod(callback, Any)!)!;
        var native = target == "" ? typeof(FileStream).GetMethod(method, new[] { typeof(bool) })
            : Production(target).GetMethod(method, Any);
        harmony.GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
            .Invoke(Activator.CreateInstance(harmony, "followup-e.timing"), new object?[] {
                native, prefix ? patch : null, prefix ? null : patch, null, null });
        return new { Armed = true };
    }

    private static void AfterProgress(Guid __0, string __2)
    {
        if (__0 == TimingOwner && __2 == TimingPhase) Pause();
    }
    private static void BeforeReady(Guid __0, string __2)
    {
        if (__0 == TimingOwner && __2 == "Ready") Pause();
    }
    private static void AfterRegistration(object __0, bool __result)
    {
        if (__result && (Guid)Get(__0, "OwnerUserId")! == TimingOwner
            && Interlocked.Increment(ref JournalWrites) == 2) Pause();
    }
    private static void SlowLocalInput(System.Diagnostics.ProcessStartInfo __result)
    {
        var args = __result.ArgumentList;
        if (!args.Any(value => value.Contains(TimingOwner.ToString("N"), StringComparison.Ordinal))) return;
        args.Insert(0, "--limit-rate");
        args.Insert(1, "32K");
        Volatile.Write(ref Reached, 1);
    }
    private static int JournalWrites;
    private static void BeforeFlush(FileStream __instance, bool __0)
    {
        // Begin, reserve the native root, then activate. Interrupt the
        // temporary activation document before its durable flush and rename.
        if (__0 && Path.GetFileName(__instance.Name).StartsWith(TimingOwner.ToString("N") + ".json.", StringComparison.Ordinal)
            && Path.GetFileName(Path.GetDirectoryName(__instance.Name)) == "publication-owners"
            && !__instance.Name.Contains(".required.", StringComparison.Ordinal)
            && Interlocked.Increment(ref JournalWrites) == 3)
            Pause();
    }
    private static void BeforeDelete(string __0)
    {
        if (__0.Split(Path.DirectorySeparatorChar).Contains(TimingOwner.ToString("N"))) Pause();
    }
    private static void Pause()
    {
        if (Interlocked.Exchange(ref Reached, 1) == 0) ResumeTiming.Wait(TimeSpan.FromSeconds(45));
    }
}
