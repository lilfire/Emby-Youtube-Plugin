using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using HarmonyLib;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace PersonalChannelsFixture;

[Route("/PersonalChannelsFixture/NativeScopeCrash", "GET,POST")]
[Authenticated(Roles = "Admin")]
public sealed class NativeScopeCrash : IReturn<object>
{
    public long RootKey { get; set; }
    public string OwnerUserId { get; set; } = "";
    public string Scenario { get; set; } = "";
}

public sealed partial class FixtureService
{
    public object Get(NativeScopeCrash request) => ScopeCrashProbe.Snapshot();
    public object Post(NativeScopeCrash request)
    {
        var owner = _users.GetUserById(request.OwnerUserId);
        var root = _library.GetItemById(request.RootKey);
        var folder = _library.GetVirtualFolders().SingleOrDefault(value => value.ItemId == request.RootKey.ToString());
        if (owner?.Name != "native-privacy-fixture-a" || owner.Policy.IsAdministrator
            || root?.Name != "Private Native Fixture a" || folder == null || folder.Locations.Length != 1
            || Path.GetFullPath(folder.Locations[0]) != "/config/verification/PersonalChannels/bin/native-client/a"
            || !OperatingSystem.IsLinux())
            throw new ArgumentException("Only the isolated Linux synthetic A fixture is permitted");
        return ScopeCrashProbe.Run(owner.Id, request.Scenario);
    }
}

// Test-only instrumentation: real production file operations, real server kill.
// Never bypasses a production check or returns a synthetic HTTP denial.
internal static class ScopeCrashProbe
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    [ThreadStatic] private static bool Armed;
    [ThreadStatic] private static int Moves;
    private static int StopAfter;
    private static bool Installed, Paused;
    private static string Scenario = "";
    internal static object Snapshot() => new { Installed, Paused = Volatile.Read(ref Paused), Scenario, StopAfter };
    private static object Create(Assembly assembly, string name, string directory) =>
        Activator.CreateInstance(assembly.GetType("Emby.YouTubePlugin." + name, true)!, Flags, null, new object[] { directory }, null)!;
    private static object Invoke(object target, string method, params object?[] args) => target.GetType().GetMethod(method, Flags)!.Invoke(target, args)!;
    internal static object Run(Guid owner, string scenario)
    {
        if (scenario is not ("first-scope-write" or "alias-update" or "complete-scope-index" or "committed-update"))
            throw new ArgumentException("Unknown synthetic crash scenario");
        if (Installed) throw new InvalidOperationException("Only one crash per server process");
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name == "Emby.YouTubePlugin");
        var directory = Path.Combine(Path.GetDirectoryName(FixturePlugin.StatePath)!, "youtube-personal");
        var scopes = Create(assembly, "PersonalYouTubePrivateScopes", directory);
        var bindings = Create(assembly, "PersonalYouTubeNativeBindings", directory);
        var journal = Create(assembly, "PersonalYouTubePublicationJournal", directory);
        var snapshot = Invoke(Create(assembly, "PersonalYouTubeStore", directory), "Prepare", owner);
        var ledger = Invoke(bindings, "ReadAccessSnapshot", owner);
        var items = ledger.GetType().GetProperty("Items")!.GetValue(ledger)!;
        var entries = Invoke(journal, "Entries");
        var gate = scopes.GetType().GetField("_gate", Flags)!.GetValue(scopes)!;
        var path = Path.Combine(directory, "private-source-scopes.json");
        var marker = Path.Combine(directory, "private-source-scopes.required");
        lock (gate)
        {
            Scenario = scenario;
            StopAfter = scenario == "committed-update" ? 2 : 1;
            new Harmony("isolated-native-scope-crash").Patch(scopes.GetType().GetMethod("Persist", Flags)!,
                transpiler: new HarmonyMethod(typeof(ScopeCrashProbe), nameof(Transpile)));
            Installed = true;
            // Only synthetic fixture state is reset; lock excludes concurrent
            // scope readers. Intact owner records were read above.
            if (scenario == "first-scope-write") { File.Delete(path); File.Delete(marker); }
            if (scenario == "complete-scope-index")
            {
                var text = File.ReadAllText(path);
                if (!text.Contains("\"Complete\":true")) throw new InvalidOperationException("Complete baseline required");
                File.WriteAllText(path, text.Replace("\"Complete\":true", "\"Complete\":false"));
                File.WriteAllText(marker, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
            }
            Armed = true;
            try
            {
                if (scenario is "first-scope-write" or "complete-scope-index") Invoke(scopes, "Reconcile", items, entries);
                else
                {
                    var native = bindings.GetType().GetNestedType("NativeItem", BindingFlags.NonPublic)!;
                    var aliases = Array.CreateInstance(native, 1);
                    aliases.SetValue(Activator.CreateInstance(native, new object[] { 999999999L, Guid.Parse("66666666-6666-6666-6666-666666666666") }), 0);
                    Invoke(scopes, "Remember", snapshot, null, aliases);
                }
            }
            finally { Armed = false; }
        }
        throw new InvalidOperationException("Expected server kill was not reached");
    }
    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var count = 0;
        var move = typeof(File).GetMethod(nameof(File.Move), new[] { typeof(string), typeof(string), typeof(bool) })!;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(move))
            {
                count++;
                yield return new CodeInstruction(OpCodes.Call, typeof(ScopeCrashProbe).GetMethod(nameof(AfterMove), Flags)!);
            }
        }
        if (count != 2) throw new InvalidOperationException("Scope persistence contract changed");
    }
    private static void AfterMove()
    {
        if (!Armed || ++Moves != StopAfter) return;
        Volatile.Write(ref Paused, true);
        new ManualResetEvent(false).WaitOne();
    }
}
