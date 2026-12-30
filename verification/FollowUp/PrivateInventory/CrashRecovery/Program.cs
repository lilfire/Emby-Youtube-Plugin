using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text.Json;
using Emby.YouTubePlugin;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Access = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.Access;
using NativeItem = Emby.YouTubePlugin.PersonalYouTubeNativeBindings.NativeItem;

if (args.Length > 1 && args[0] == "child")
{
    Probe.Child(args[1], args[2], args[3]);
    return;
}
var root = Directory.CreateTempSubdirectory("scope-crash-proof-").FullName;
var rows = new List<object>();
var completed = false;
void Check(string name, bool pass)
{
    rows.Add(new { Name = name, Pass = pass });
    if (!pass) throw new InvalidOperationException(name);
}
Process Start(string mode, string directory, string scenario)
{
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var value in new[] { Assembly.GetExecutingAssembly().Location, "child", mode, directory, scenario }) info.ArgumentList.Add(value);
    return Process.Start(info)!;
}
void Run(string mode, string directory, string scenario)
{
    using var process = Start(mode, directory, scenario);
    if (!process.WaitForExit(20000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(mode); }
    if (process.ExitCode != 0) throw new InvalidOperationException(mode + ": " + process.StandardError.ReadToEnd());
}
try
{
    foreach (var scenario in new[] { "first-migration", "alias-update", "complete-migration", "committed-update" })
    {
        var directory = Path.Combine(root, scenario);
        Directory.CreateDirectory(directory);
        Run("setup", directory, scenario);
        Check(scenario + ": fresh-process owner/foreign/public positive and negative controls", true);
        using (var writer = Start("write", directory, scenario))
        {
            try
            {
                var timer = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(directory, "paused")) && !writer.HasExited && timer.ElapsedMilliseconds < 20000) Thread.Sleep(10);
                Check(scenario + ": writer paused at the audited replacement boundary", File.Exists(Path.Combine(directory, "paused")) && !writer.HasExited);
                writer.Kill(true);
                writer.WaitForExit();
                Check(scenario + ": writer forcibly terminated before returning to caller", writer.ExitCode != 0 && !File.Exists(Path.Combine(directory, "returned")));
            }
            finally { if (!writer.HasExited) { writer.Kill(true); writer.WaitForExit(); } }
        }
        var json = Path.Combine(directory, "private-source-scopes.json");
        var marker = Path.Combine(directory, "private-source-scopes.required");
        var jsonHash = Probe.Hash(json);
        var markerHash = Probe.Hash(marker);
        Check(scenario + ": durable pair has expected integrity state", (File.ReadAllText(marker) == jsonHash) == (scenario == "committed-update"));
        for (var restart = 1; restart <= 2; restart++)
        {
            Run("verify", directory, scenario);
            Check(scenario + $": restart {restart} production resolver has expected access outcome", true);
            Check(scenario + $": restart {restart} does not silently repair persisted authority", Probe.Hash(json) == jsonHash && Probe.Hash(marker) == markerHash);
        }
    }
    completed = true;
}
finally
{
    // Only the concrete temp directory created above is deleted.
    Directory.Delete(root, true);
    var output = Path.GetFullPath(args.Length > 0 ? args[0] : "verification/FollowUp/PrivateInventory/CrashRecovery/EVIDENCE.json");
    var report = new { Completed = completed, ProductionDLLSHA256 = Probe.Hash(typeof(Plugin).Assembly.Location),
        SourceSHA256 = new[] { "src/Emby/AccessControl/PersonalYouTubePrivateScopes.cs", "src/Personal/Recovery/PersonalYouTubePublicationJournal.cs", "src/Emby/Native/PersonalYouTubeNativeBindings.cs", "src/Emby/Native/PersonalYouTubeNativeAccess.cs", "verification/FollowUp/PrivateInventory/CrashRecovery/Program.cs" }.ToDictionary(path => path, Probe.Hash),
        EmbyVersion = "SDK adapter 4.9.1.90; no native Emby server", Platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        Scope = "Production PrivateScopes.Persist, journal, bindings and access resolver. Test-only Harmony transpiler pauses immediately after File.Move; parent kills child. Fresh processes verify SDK library adapter. No HTTP, native DB, Google, power-loss simulation or production access.",
        Observations = rows, TestDataGone = !Directory.Exists(root) };
    File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Completed={completed}; observations={rows.Count}; cleanup={!Directory.Exists(root)}");
}

public static class Probe
{
    static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    static readonly Guid Foreign = Guid.Parse("22222222-2222-2222-2222-222222222222");
    static readonly Guid Root = Guid.Parse("33333333-3333-3333-3333-333333333333");
    static readonly Guid VideoId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    static string DirectoryPath = "";
    static int Moves, StopAfter;
    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    public static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var count = 0;
        var move = typeof(File).GetMethod(nameof(File.Move), new[] { typeof(string), typeof(string), typeof(bool) })!;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(move))
            {
                count++;
                yield return new CodeInstruction(OpCodes.Call, typeof(Probe).GetMethod(nameof(AfterMove))!);
            }
        }
        if (count != 2) throw new InvalidOperationException("Persist replacement contract changed");
    }
    public static void AfterMove()
    {
        if (++Moves != StopAfter) return;
        using (var signal = new FileStream(Path.Combine(DirectoryPath, "paused"), FileMode.CreateNew, FileAccess.Write)) signal.Flush(true);
        new ManualResetEvent(false).WaitOne();
    }
    public static void Child(string mode, string directory, string scenario)
    {
        DirectoryPath = directory;
        var profiles = new PersonalYouTubeStore(directory);
        var journal = new PersonalYouTubePublicationJournal(directory);
        var bindings = new PersonalYouTubeNativeBindings(directory);
        var scopes = new PersonalYouTubePrivateScopes(directory);
        var library = DispatchProxy.Create<ILibraryManager, CrashLibrary>();
        var adapter = (CrashLibrary)library;
        var access = new PersonalYouTubeNativeAccess(directory, library);
        var root = new CollectionFolder { InternalId = 1, Id = Root };
        var own = new Video { InternalId = 2, Id = VideoId, ParentId = 1 };
        var publicItem = new Video { InternalId = 3, Id = Guid.Parse("55555555-5555-5555-5555-555555555555"), Path = Path.Combine(directory, "public.mp4") };
        adapter.Items = new BaseItem[] { root, own, publicItem };
        var owner = new User { Id = Owner, InternalId = 901, Policy = new() };
        var foreign = new User { Id = Foreign, InternalId = 902, Policy = new() };
        if (mode == "setup")
        {
            profiles.Save(Owner, 0, new[] { "UC" + new string('a', 22) }, "synthetic-key", false);
            var prepared = profiles.Prepare(Owner);
            journal.Begin(prepared);
            journal.ReserveRootIdentity(prepared, Root);
            bindings.Register(prepared, new[] { new NativeItem(1, Root), new NativeItem(2, VideoId) });
            journal.Activate(prepared, new NativeItem(1, Root));
            File.WriteAllText(Path.Combine(directory, "prepared.json"), JsonSerializer.Serialize(prepared));
        }
        if (mode is "setup" or "verify")
        {
            var torn = mode == "verify" && scenario != "committed-update";
            foreach (var (item, user, expected) in new[] {
                (own, owner, Access.Allowed), (own, foreign, Access.Denied), (own, (User)null!, Access.Denied),
                (publicItem, owner, Access.Unknown), (publicItem, foreign, Access.Unknown) })
            {
                var rejected = false;
                Access? actual = null;
                try { actual = access.DecideItem(item, user); } catch (InvalidDataException) { rejected = true; }
                if (torn ? !rejected : rejected || actual != expected) throw new InvalidOperationException("Unexpected access outcome");
            }
            if (mode == "verify" && scenario == "committed-update")
            {
                if (!scopes.ReadComplete().Contains(4, null) || journal.DecideAbsentReference("4") != Access.Denied)
                    throw new InvalidOperationException("Committed new alias was not retained as private");
            }
            return;
        }
        var snapshot = JsonSerializer.Deserialize<PersonalYouTubeStore.Prepared>(File.ReadAllText(Path.Combine(directory, "prepared.json")))!;
        if (scenario == "first-migration")
        {
            File.Delete(Path.Combine(directory, "private-source-scopes.json"));
            File.Delete(Path.Combine(directory, "private-source-scopes.required"));
        }
        if (scenario == "complete-migration")
        {
            var path = Path.Combine(directory, "private-source-scopes.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"Complete\":true", "\"Complete\":false"));
            File.WriteAllText(Path.Combine(directory, "private-source-scopes.required"), Hash(path));
        }
        StopAfter = scenario == "committed-update" ? 2 : 1;
        new Harmony("isolated-scope-crash-probe").Patch(AccessTools.Method(typeof(PersonalYouTubePrivateScopes), "Persist"),
            transpiler: new HarmonyMethod(typeof(Probe), nameof(Transpile)));
        if (scenario is "first-migration" or "complete-migration") access.DecideItem(own, owner);
        else scopes.Remember(snapshot, aliases: new[] { new NativeItem(4, Guid.Parse("66666666-6666-6666-6666-666666666666")) });
        File.WriteAllText(Path.Combine(directory, "returned"), "unexpected");
        throw new InvalidOperationException("Crash boundary was not reached");
    }
}
public class CrashLibrary : DispatchProxy
{
    internal BaseItem[] Items = Array.Empty<BaseItem>();
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "GetItemById" => args![0] is long id ? Items.SingleOrDefault(item => item.InternalId == id) : Items.SingleOrDefault(item => item.Id == (Guid)args![0]!),
        "GetCollectionFolders" => Array.Empty<Folder>(),
        "GetVirtualFolders" => new List<MediaBrowser.Model.Entities.VirtualFolderInfo>(),
        _ => throw new NotSupportedException(method.Name)
    };
}
