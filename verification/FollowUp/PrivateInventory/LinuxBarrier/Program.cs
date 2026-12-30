using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Real native method bodies and production Harmony callbacks, with deliberately
// uninitialized native instances. A lower-priority test prefix skips native I/O.
// This is a runtime boundary probe, not a running Emby database/server test.
var system = Path.GetFullPath(args[0]);
var pluginFile = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var baseline = args.Length > 3 && args[3] == "baseline";
var unsupported = args.Length > 3 && args[3] == "unsupported";
AssemblyLoadContext.Default.Resolving += (_, name) => {
    var file = Path.Combine(system, name.Name + ".dll");
    return File.Exists(file) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(file) : null;
};
var plugin = AssemblyLoadContext.Default.LoadFromAssemblyPath(pluginFile);
var native = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(system, "Emby.Server.Implementations.dll"));
var controller = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(system, "MediaBrowser.Controller.dll"));
var sqlite = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(system, "Emby.Sqlite.dll"));
var raw = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(system, "SQLitePCLRawEx.core.dll"));
var server = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(system, "EmbyServer.dll"));
var provider = sqlite.GetTypes().Concat(raw.GetTypes()).Concat(server.GetTypes()).Concat(native.GetTypes())
    .Single(type => !type.IsAbstract && type.GetInterfaces().Any(value => value.FullName == "SQLitePCLEx.ISQLite3Provider"));
raw.GetType("SQLitePCLEx.raw", true)!.GetMethod("SetProvider")!.Invoke(null, new[] { Activator.CreateInstance(provider) });
var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
var barrier = plugin.GetType("Emby.YouTubePlugin.PersonalYouTubeNativeSourceBarrier", true)!;
object State() => barrier.GetMethod("Snapshot", flags)!.Invoke(null, null)!;
T Read<T>(object state, string name) => (T)state.GetType().GetProperty(name)!.GetValue(state)!;
var observations = new List<object>();
void Check(string label, bool pass) {
    observations.Add(new { Label = label, Pass = pass });
    if (!pass) throw new InvalidOperationException(label);
}
string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
object Empty(Type type) => RuntimeHelpers.GetUninitializedObject(type);
var libraryType = native.GetType("Emby.Server.Implementations.Library.LibraryManager", true)!;
var repositoryType = native.GetType("Emby.Server.Implementations.Data.SqliteItemRepository", true)!;
var repository = Empty(repositoryType);
var library = Empty(libraryType);
for (var type = libraryType; type != null; type = type.BaseType)
    foreach (var field in type.GetFields(flags | BindingFlags.DeclaredOnly).Where(field => !field.IsStatic && field.FieldType.IsInstanceOfType(repository)))
        field.SetValue(library, repository);
Check("Adapter supplies the actual native repository property", ReferenceEquals(libraryType.GetProperty("ItemRepository", flags)!.GetValue(library), repository));
if (unsupported) {
    // Fault the accepted build fingerprint, not the native implementation.
    // This separate process verifies the production rejection before patching.
    var contracts = (HashSet<string>)barrier.GetField("LinuxContracts", flags)!.GetValue(null)!;
    contracts.Remove(contracts.First()); contracts.Add(new string('0', 64));
}
var installed = (bool)barrier.GetMethod("Install", flags)!.Invoke(null, new[] { library })!;
Check(baseline ? "Released DLL rejects Linux repository contract" : unsupported ? "Unknown repository fingerprint rejects before patch installation" : "Candidate installs all Linux production source patches", installed == !(baseline || unsupported));
if (unsupported) {
    Check("Rejected repository contract has bounded failure reason", Read<string>(State(), "Error") == "RepositoryContract");
    Check("Rejected repository contract retains no patched instance", barrier.GetField("_repository", flags)!.GetValue(null) == null);
}
if (!baseline && !unsupported) {
    Check("Successful barrier has no error", Read<string>(State(), "Error") == "");
    var harmony = AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == "0Harmony");
    var harmonyType = harmony.GetType("HarmonyLib.Harmony", true)!;
    var hm = harmony.GetType("HarmonyLib.HarmonyMethod", true)!;
    var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
    var owner = Activator.CreateInstance(harmonyType, "isolated-linux-source-boundary")!;
    var callback = typeof(Probe).GetMethod(nameof(Probe.Before))!;
    var prefix = Activator.CreateInstance(hm, callback)!;
    hm.GetField("priority")!.SetValue(prefix, 700);
    Probe.Snapshot = State;
    var folderType = controller.GetType("MediaBrowser.Controller.Entities.CollectionFolder", true)!;
    var names = new HashSet<string> { "SaveItems", "DeleteItems", "UpdateValuesIfNeeded", "SaveImages", "DeleteObsoleteCollectionFolderAncestorIds", "UpdatePeople", "SetItemExtradata", "ClearItemExtradata" };
    var structureNames = new HashSet<string> { "AddVirtualFolder", "AddMediaPaths", "AddMediaPathInternal", "UpdateMediaPath", "RemoveVirtualFolder", "RemoveMediaPath", "AddBackMediaPathToAllCollectionFolders" };
    var methods = repositoryType.GetMethods(flags).Where(method => method.DeclaringType == repositoryType && names.Contains(method.Name))
        .Concat(libraryType.GetMethods(flags).Where(method => method.DeclaringType == libraryType && structureNames.Contains(method.Name)))
        .Concat(folderType.GetMethods(flags).Where(method => method.DeclaringType == folderType && method.Name is "UpdateLibraryOptions" or "SaveLibraryOptions")).ToArray();
    Check("Exactly 25 audited native mutation entry points", methods.Length == 25);
    var folder = Empty(folderType);
    foreach (var method in methods) {
        patch.Invoke(owner, new object?[] { method, prefix, null, null, null });
        var instance = method.IsStatic ? null : method.DeclaringType == repositoryType ? repository : method.DeclaringType == libraryType ? library : folder;
        var arguments = method.GetParameters().Select(parameter => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
        foreach (var fault in new[] { false, true }) {
            var before = State(); Probe.Observed = null; Probe.Fault = fault; var threw = false;
            try { method.Invoke(instance, arguments); }
            catch (TargetInvocationException error) when (fault && error.InnerException is IOException) { threw = true; }
            finally { Probe.Fault = false; }
            var after = State();
            Check(method + (fault ? " fault releases writer" : " covers writer before native I/O"),
                Probe.Observed != null && Read<int>(Probe.Observed, "Writers") > Read<int>(before, "Writers")
                && Read<int>(after, "Writers") == Read<int>(before, "Writers")
                && Read<long>(after, "Version") > Read<long>(before, "Version") && threw == fault && Read<bool>(after, "Installed"));
        }
    }
    var state = State(); var version = Read<long>(state, "Version");
    var reader = (IDisposable)barrier.GetMethod("EnterRead", flags)!.Invoke(null, new object[] { version })!;
    var rejected = false;
    try { barrier.GetMethod("Begin", flags)!.Invoke(null, new object[] { false }); }
    catch (TargetInvocationException error) when (error.InnerException is IOException) { rejected = true; }
    finally { reader.Dispose(); }
    Check("Transaction write rejects active reader without waiting", rejected && Read<int>(State(), "Readers") == 0);
    reader = (IDisposable)barrier.GetMethod("EnterRead", flags)!.Invoke(null, new object[] { version })!;
    var save = methods.First(method => !method.IsStatic && method.DeclaringType == repositoryType && method.Name == "SaveItems");
    var saveArguments = save.GetParameters().Select(parameter => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null).ToArray();
    Task? pending = null;
    try {
        using (ExecutionContext.SuppressFlow()) pending = Task.Run(() => save.Invoke(repository, saveArguments));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Read<int>(State(), "Waiting") == 0 && !pending.IsCompleted && DateTime.UtcNow < deadline) Thread.Sleep(10);
        Check("Actual native mutation waits while another context holds reader", !pending.IsCompleted && Read<int>(State(), "Waiting") == 1 && Read<int>(State(), "Writers") == 0);
    } finally { reader.Dispose(); }
    Check("Native writer completes after reader releases", pending!.Wait(TimeSpan.FromSeconds(5)) && Read<int>(State(), "Waiting") == 0 && Read<int>(State(), "Writers") == 0 && Read<int>(State(), "Readers") == 0);
    Check("Actual native mutation invalidates the previous source version", !(bool)barrier.GetMethod("IsCurrent", flags)!.Invoke(null, new object[] { version })!);
    // Remove one production prefix while leaving its finalizer and the audit
    // prefix intact: patch metadata elsewhere must not keep the cache eligible.
    var productionPrefix = barrier.GetMethod("BeforeMutation", flags)!;
    var unpatch = harmonyType.GetMethod("Unpatch", new[] { typeof(MethodBase), typeof(MethodInfo) })!;
    unpatch.Invoke(owner, new object[] { methods.First(method => !method.IsStatic && method.DeclaringType == repositoryType), productionPrefix });
    var lost = State();
    Check("Lost production patch disables the barrier with bounded diagnostics", !Read<bool>(lost, "Installed") && Read<string>(lost, "Error") == "PatchLost");
    Check("Lost production patch invalidates old source versions", !(bool)barrier.GetMethod("IsCurrent", flags)!.Invoke(null, new object[] { version })!);
}
var evidence = new {
    Completed = true, Baseline = baseline, UnsupportedFingerprint = unsupported, Platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
    Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    PluginSHA256 = Hash(pluginFile), NativeSHA256 = Hash(Path.Combine(system, "Emby.Server.Implementations.dll")),
    ControllerSHA256 = Hash(Path.Combine(system, "MediaBrowser.Controller.dll")), Observations = observations,
    ServerStarted = false, NativeInstances = "Uninitialized adapter; lower-priority prefix skips native I/O; actual native methods and production callbacks patched",
    TestData = "No profiles, native DB, media or server configuration created"
};
File.WriteAllText(output, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Runtime boundary checks: {observations.Count}; baseline={baseline}");

public static class Probe {
    public static Func<object> Snapshot = null!;
    public static object? Observed;
    public static bool Fault;
    public static bool Before() {
        Observed = Snapshot();
        if (Fault) throw new IOException("Isolated boundary failure");
        return false;
    }
}
