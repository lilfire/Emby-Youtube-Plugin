using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace PersonalChannelsFixture;

// Timing only: track the actual completed list writer and pause its native write.
internal static class NativeListWriteGate
{
    private static object? ProductionWriters;
    private static MethodInfo? TryGetWriter;
    private static readonly object Gate = new();
    private static readonly ManualResetEventSlim Signal = new(false);
    private static bool Installed, Armed, Reached, Active, TimedOut, AfterCheck;
    private static bool Many;
    private static int ReachedCount,ActiveCount;
    private static readonly HashSet<object> Seen=new(ReferenceEqualityComparer.Instance);
    private static Guid Owner;
    internal static object Arm(IUserManager users, string ownerId, bool afterCheck = false, bool many = false)
    {
        var owner = users.GetUserById(ownerId);
        if (owner == null || owner.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator)
            throw new ArgumentException("Only synthetic A write timing");
        lock (Gate)
        {
            if (Active || Armed) throw new InvalidOperationException("Write gate already armed");
            if (Installed && AfterCheck != afterCheck) throw new InvalidOperationException("Restart required to change timing order");
            if (!Installed)
            {
                var production = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "Emby.YouTubePlugin");
                ProductionWriters = production.GetType("Emby.YouTubePlugin.PersonalYouTubeItemListGate", true)!
                    .GetField("Writers", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                TryGetWriter = ProductionWriters.GetType().GetMethod("TryGetValue")!;
                var writer = AppDomain.CurrentDomain.GetAssemblies().Select(value => value.GetType("Emby.Server.Implementations.HttpServer.StreamWriter"))
                    .Single(value => value != null)!;
                var harmony = new Harmony("isolated-native-list-write-timing");
                harmony.Patch(writer.GetMethod("WriteToAsync")!, prefix: new HarmonyMethod(typeof(NativeListWriteGate), nameof(BeforeWrite)) { priority = afterCheck ? 100 : 1000 });
                Installed = true;
            }
            AfterCheck = afterCheck; Owner = owner.Id; Armed = true; Reached = Active = TimedOut = false; Many=many;ReachedCount=ActiveCount=0;Seen.Clear();Signal.Reset();
            return Snapshot();
        }
    }
    private static void BeforeWrite(object __instance)
    {
        lock (Gate)
        {
            if (!Armed || Reached && !Many || Seen.Contains(__instance)) return;
            // Read the actual production registration. Patching Finish after
            // callers have JIT-inlined its async kickoff can miss this writer.
            var lookup = new object?[] { __instance, null };
            if (!(bool)TryGetWriter!.Invoke(ProductionWriters, lookup)! || lookup[1] == null
                || (Guid)lookup[1]!.GetType().GetProperty("Owner")!.GetValue(lookup[1])! != Owner) return;
            Seen.Add(__instance);ReachedCount++;ActiveCount++;Active = Reached = true;
        }
        var released = Signal.Wait(TimeSpan.FromSeconds(25));
        lock (Gate) { TimedOut |= !released;ActiveCount--;Active=ActiveCount>0;if(!Many || !released)Armed=false; }
    }
    internal static object Release() { lock (Gate) { Signal.Set();Armed=false; return Snapshot(); } }
    internal static object Snapshot() { lock (Gate) return new { Installed, Armed, Reached, Active, TimedOut, AfterCheck,Many,ReachedCount,ActiveCount }; }
}
