using System.Reflection;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/TransferProgress", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class DTransferProgressRequest : IReturn<object> { public long ItemId { get; set; } }

public sealed partial class FixtureService
{
    public object Get(DTransferProgressRequest request) => DTransferProgress.Snapshot();
    public object Post(DTransferProgressRequest request)
    {
        var item = _library.GetItemById(request.ItemId) ?? throw new ArgumentException("Published source required.");
        var proof = Call(Create(Production("PersonalYouTubeSourceAttestations"), Personal), "Find", item.InternalId);
        var owner = proof == null ? null : _users.GetUserById((Guid)Get(proof, "Owner")!);
        if (owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator || (string)Get(proof, "Path")! != item.Path)
            throw new ArgumentException("Attested synthetic A only.");
        DTransferProgress.Install(Production("PersonalYouTubeVideoSource"), Production("PersonalYouTubeTransferLease"), Personal, owner.Id, item.InternalId);
        return DTransferProgress.Snapshot();
    }
}

// Observation only: never pauses, replaces a result or changes native reads.
// Position is the production reader's actual completed-byte counter.
internal static class DTransferProgress
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private sealed record Seen(WeakReference<object> Reader, long Binding, long Length);
    private static readonly object Gate = new();
    private static readonly List<Seen> Readers = new();
    private static Type? LeaseType;
    private static Type? LedgerType;
    private static string Directory = "";
    private static Guid Owner;
    private static long Source;
    private static bool Installed;
    internal static void Install(Type source, Type lease, string directory, Guid owner, long id)
    {
        lock (Gate)
        {
            if (Installed) throw new InvalidOperationException("Observe one source per disposable fixture.");
            Directory = directory; Owner = owner; Source = id; LeaseType = lease;
            LedgerType = source.Assembly.GetType("Emby.YouTubePlugin.PersonalYouTubeSyncLedger", true)!;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "0Harmony");
            var harmony = assembly.GetType("HarmonyLib.Harmony", true)!;
            var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", true)!;
            var instance = Activator.CreateInstance(harmony, "followup-d.read-observer")!;
            var callback = Activator.CreateInstance(methodType, typeof(DTransferProgress).GetMethod(nameof(BeforeRead), Any)!)!;
            foreach (var read in source.GetNestedType("Reader", Any)!.GetMethods(Any | BindingFlags.DeclaredOnly)
                .Where(method => method.Name == "Read" || method.Name == "ReadAsync" && method.GetParameters()[0].ParameterType == typeof(Memory<byte>)))
                harmony.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5)
                    .Invoke(instance, new object?[] { read, callback, null, null, null });
            Installed = true;
        }
    }
    private static object Field(object target, string name) => target.GetType().GetField(name, Any)!.GetValue(target)!;
    private static object Property(object target, string name) => target.GetType().GetProperty(name, Any)!.GetValue(target)!;
    private static void BeforeRead(object __instance)
    {
        lock (Gate)
        {
            if (Readers.Any(seen => seen.Reader.TryGetTarget(out var value) && ReferenceEquals(value, __instance))) return;
            var root = Field(__instance, "_root"); var id = (long)Field(__instance, "_id");
            var ledger = Field(root, "Ledger");
            var entry = ledger.GetType().GetMethod("Find", Any)!.Invoke(ledger, new object[] { id });
            if (entry == null || (long)Property(Property(entry, "Identity"), "SourceId") != Source) return;
            Readers.Add(new(new WeakReference<object>(__instance), id, (long)Field(__instance, "_length")));
        }
    }
    internal static object Snapshot()
    {
        lock (Gate)
        {
            var lease = LeaseType?.GetMethod("Snapshot", Any)!.Invoke(null, new object[] { Directory, Owner });
            return new { Installed, SourceId = Source, Held = lease != null && (bool)Property(lease, "Held"), Waiting = lease == null ? 0 : (int)Property(lease, "Waiting"),
                WindowsReplaceRetries = LedgerType == null ? 0 : (long)LedgerType.GetProperty("WindowsReplaceRetries", Any)!.GetValue(null)!,
                WindowsReplaceTimeouts = LedgerType == null ? 0 : (long)LedgerType.GetProperty("WindowsReplaceTimeouts", Any)!.GetValue(null)!,
                Readers = Readers.Select(seen => {
                    var alive = seen.Reader.TryGetTarget(out var reader);
                    return new { BindingId = seen.Binding, Length = seen.Length, Alive = alive,
                        Position = alive ? (long)Field(reader!, "_position") : (long?)null };
                }).ToArray() };
        }
    }
}
