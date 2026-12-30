using System.Reflection;
using System.Runtime.Loader;
using Emby.YouTubePlugin;

internal static class CompatibilityChecks
{
    // Load a trusted local build in isolation, never register its Harmony hooks.
    internal static void Compare(string path, string? web)
    {
        var context = new AssemblyLoadContext("comparison", isCollectible: true);
        try
        {
            var original = context.LoadFromAssemblyPath(Path.GetFullPath(path));
            var current = typeof(Plugin).Assembly;
            if (original.GetName().Name != current.GetName().Name)
                throw new InvalidDataException("Unexpected baseline assembly.");
            static IEnumerable<string> Surface(Assembly assembly) =>
                assembly.GetExportedTypes().SelectMany(type => type.GetMembers(
                    BindingFlags.Public | BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static)
                    .Select(member => type.FullName + "." + member).Prepend(type.FullName!));
            if (original.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion != Plugin.BuildVersion)
                throw new InvalidDataException("Expected a build of the same preview and source revision.");
            if (!Surface(original).Order().SequenceEqual(Surface(current).Order()))
                throw new Exception("Public API differs between builds");
            Console.WriteLine($"PASS {Surface(current).Count()} matching public types and members");

            var resources = original.GetManifestResourceNames();
            if (!resources.Order().SequenceEqual(current.GetManifestResourceNames().Order()))
                throw new Exception("Manifest names changed");
            foreach (var name in resources.Where(name => !name.EndsWith(".dll")))
            {
                using var before = original.GetManifestResourceStream(name)!;
                using var after = current.GetManifestResourceStream(name)!;
                if (!System.Security.Cryptography.SHA256.HashData(before).SequenceEqual(
                     System.Security.Cryptography.SHA256.HashData(after)))
                    throw new Exception("Resource bytes changed for " + name);
            }
            Console.WriteLine($"PASS {resources.Length} manifest names and non-DLL resource contents");
            if (web == null) return;
            var patch = original.GetType("Emby.YouTubePlugin.DashboardModulePatcher", true)!
                .GetMethod("PatchResource", BindingFlags.Static | BindingFlags.NonPublic)!;
            foreach (var module in new[] { "app.js", "item/item.js", "modules/common/playback/playbackmanager.js",
                         "modules/youtubeplayer/plugin.js", "modules/youtubeplayer/plugin_webview.js", "videoosd/videoosd.js" })
            {
                var source = File.ReadAllText(Path.Combine(web, module));
                var expected = (string)patch.Invoke(null, new object[] { module, source })!;
                if (DashboardModulePatcher.PatchResource(module, source) != expected)
                    throw new Exception("Dashboard transformation changed for " + module);
                Console.WriteLine("PASS matching output for " + module);
            }
        }
        finally { context.Unload(); }
    }
}
