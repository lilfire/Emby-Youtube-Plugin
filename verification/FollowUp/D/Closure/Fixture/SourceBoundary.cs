using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/SourceBoundary", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DSourceBoundaryRequest : IReturn<object>
{
    public long ItemId { get; set; }
    public string Phase { get; set; } = "";
    public bool Release { get; set; }
}

public sealed partial class FixtureService
{
    public object Get(DSourceBoundaryRequest request) => DSourceBoundary.Snapshot();
    public object Post(DSourceBoundaryRequest request)
    {
        if (request.Release) return DSourceBoundary.Release();
        var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Published fixture source required.");
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", item.InternalId);
        var owner = proof == null ? null : _users.GetUserById((Guid)Get(proof, "Owner")!);
        if (proof == null || owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator
            || (string)Get(proof, "Path")! != item.Path) throw new ArgumentException("Attested synthetic A only.");
        return DSourceBoundary.Arm(item.InternalId, item.Path, request.Phase, Production("PersonalYouTubeVideoSource"), Production("PersonalYouTubeSyncInput"));
    }
}

// Timing only. Every callback returns to the unchanged production hash,
// frozen-input and per-read authority checks. No access or byte adapter.
internal static class DSourceBoundary
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly object Gate = new();
    private static readonly ManualResetEventSlim Signal = new(false);
    private static bool Installed, Armed, Reached, Active, TimedOut;
    private static string Phase = "", SourcePath = "";
    private static long SourceId, ReadPosition;
    internal static object Arm(long sourceId, string path, string phase, Type source, Type input)
    {
        if (phase is not ("BeforeFreeze" or "AfterFreeze" or "BeforeRead" or "AfterSomeBytes")) throw new ArgumentException("Unknown timing boundary.");
        lock (Gate)
        {
            if (Armed || Active) throw new InvalidOperationException("Timing boundary already active.");
            if (!Installed)
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "0Harmony");
                var harmonyType = assembly.GetType("HarmonyLib.Harmony", true)!;
                var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
                var harmony = Activator.CreateInstance(harmonyType, "followup-d.source-timing")!;
                var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
                object Callback(string name) => Activator.CreateInstance(methodType, typeof(DSourceBoundary).GetMethod(name, Any)!)!;
                patch.Invoke(harmony, new object?[] { input.GetMethod("Create", Any), Callback(nameof(BeforeCreate)), Callback(nameof(AfterCreate)), null, null });
                var reader = source.GetNestedType("Reader", Any)!;
                foreach (var read in reader.GetMethods(Any | BindingFlags.DeclaredOnly).Where(method => method.Name == "Read"
                    || method.Name == "ReadAsync" && method.GetParameters()[0].ParameterType == typeof(Memory<byte>)))
                    patch.Invoke(harmony, new object?[] { read, Callback(nameof(BeforeRead)), null, null, null });
                Installed = true;
            }
            SourceId = sourceId; SourcePath = Path.GetFullPath(path); Phase = phase;
            ReadPosition = 0;
            Armed = true; Reached = Active = TimedOut = false; Signal.Reset();
            return Snapshot();
        }
    }
    private static void BeforeCreate(string __0) { if (Phase == "BeforeFreeze" && Path.GetFullPath(__0) == SourcePath) Pause(); }
    private static void AfterCreate(string __0) { if (Phase == "AfterFreeze" && Path.GetFullPath(__0) == SourcePath) Pause(); }
    private static void BeforeRead(object __instance)
    {
        if (Phase is not ("BeforeRead" or "AfterSomeBytes")) return;
        var type = __instance.GetType();
        var position = (long)type.GetField("_position", Any)!.GetValue(__instance)!;
        if (Phase == "AfterSomeBytes" && position < 65536) return;
        var root = type.GetField("_root", Any)!.GetValue(__instance)!;
        var ledger = root.GetType().GetField("Ledger", Any)!.GetValue(root)!;
        var id = type.GetField("_id", Any)!.GetValue(__instance)!;
        var entry = ledger.GetType().GetMethod("Find", Any)!.Invoke(ledger, new[] { id });
        var identity = entry?.GetType().GetProperty("Identity")!.GetValue(entry);
        if (identity != null && (long)identity.GetType().GetProperty("SourceId")!.GetValue(identity)! == SourceId)
        {
            lock (Gate) { if (Armed && !Reached) ReadPosition = position; }
            Pause();
        }
    }
    private static void Pause()
    {
        lock (Gate) { if (!Armed || Reached) return; Reached = Active = true; }
        var released = Signal.Wait(TimeSpan.FromSeconds(25));
        lock (Gate) { TimedOut = !released; Armed = Active = false; }
    }
    internal static object Release() { lock (Gate) { Signal.Set(); Armed = false; return Snapshot(); } }
    internal static object Snapshot() { lock (Gate) return new { Installed, Armed, Reached, Active, TimedOut, Phase, SourceId, ReadPosition }; }
}
