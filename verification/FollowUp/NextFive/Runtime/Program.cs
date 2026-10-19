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

var state=State();
Check("Known native contract installs; other build explicitly rejects", installed == !baseline);
if(installed) {
 var harmony=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="0Harmony");
 var ht=harmony.GetType("HarmonyLib.Harmony",true)!; var hm=harmony.GetType("HarmonyLib.HarmonyMethod",true)!;
 var instance=Activator.CreateInstance(ht,"isolated-nextfive-conflict")!;
 var patch=ht.GetMethods().Single(m=>m.Name=="Patch" && m.GetParameters().Length==5);
 var method=repositoryType.GetMethods(flags).First(m=>m.Name=="SaveItems" && m.GetParameters().Length==2);
 var competing=typeof(Conflict).GetMethod("Skip")!;
 var prefix=Activator.CreateInstance(hm,competing)!;hm.GetField("priority")!.SetValue(prefix,1000);
 var version=Read<long>(State(),"Version");
 patch.Invoke(instance,new object?[]{method,prefix,null,null,null});
 Check("Competing bool prefix invalidates cache despite retained production patches",!Read<bool>(State(),"Installed"));
 Check("Old source version rejects after patch conflict",!(bool)barrier.GetMethod("IsCurrent",flags)!.Invoke(null,new object[]{version})!);
 ht.GetMethod("Unpatch",new[]{typeof(MethodBase),typeof(MethodInfo)})!.Invoke(instance,new object[]{method,competing});
 Check("Removing competing patch restores audited chain",Read<bool>(State(),"Installed"));
 Check("Restored patch chain cannot resurrect a pre-conflict inventory",!(bool)barrier.GetMethod("IsCurrent",flags)!.Invoke(null,new object[]{version})!);
 var own=barrier.GetMethod("BeforeMutation",flags)!;
 ht.GetMethod("Unpatch",new[]{typeof(MethodBase),typeof(MethodInfo)})!.Invoke(instance,new object[]{method,own});
 Check("Lost production prefix invalidates source cache",!Read<bool>(State(),"Installed"));
}
File.WriteAllText(output,JsonSerializer.Serialize(new {Completed=true,Installed=installed,NativeVersion=native.GetName().Version!.ToString(),PluginSHA256=Hash(pluginFile),NativeSHA256=Hash(Path.Combine(system,"Emby.Server.Implementations.dll")),Scope="Real native types and production callbacks, uninitialized adapter; no native I/O/server support claim",Observations=observations},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine("Runtime contract checks: "+observations.Count);
public static class Conflict { public static bool Skip()=>false; }
