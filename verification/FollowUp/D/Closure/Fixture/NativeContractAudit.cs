using System.Reflection;
using System.Security.Cryptography;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace FollowUpBFixture;

[Route("/FollowUpD/NativeContractAudit", "GET")]
[Authenticated(Roles = "Admin")]
public sealed class DNativeContractAudit : IReturn<object> { }

public sealed partial class FixtureService
{
    // Read-only runtime diagnostics. Does not install or replace a native gate.
    public object Get(DNativeContractAudit request)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var helper = Production("PersonalYouTubeNativeContractHash");
        var signatures = helper.GetMethod("Signature", all)!;
        var canonical = helper.GetMethod("Canonical", all)!;
        var is4103 = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Emby.Api"
            && a.GetName().Version == new Version(4, 10, 3, 0));
        var prefix = is4103 ? "Linux4103" : "AuditedLinux";
        var aliases = new Dictionary<string, (string Actual, string Canonical)>(
            (IReadOnlyDictionary<string, (string Actual, string Canonical)>)helper.GetField(prefix + "Aliases", all)!.GetValue(null)!);
        var pins = new Dictionary<string, string>(
            (IReadOnlyDictionary<string, string>)helper.GetField(prefix + "Assemblies", all)!.GetValue(null)!);
        var methods = new Dictionary<string, MethodBase>();
        var assemblyHashes = new Dictionary<string, string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => pins.ContainsKey(a.GetName().Name + ".dll")))
        {
            var path = (string)helper.GetMethod("AssemblyFile", all)!.Invoke(null, new object[] { assembly })!;
            using var file = File.OpenRead(path);
            using var sha = SHA256.Create();
            assemblyHashes.Add(assembly.GetName().Name + ".dll", Convert.ToHexString(sha.ComputeHash(file)));
            if (is4103 && assembly.GetName().Name == "Emby.Dlna"
                && assemblyHashes["Emby.Dlna.dll"] == (string)helper.GetField("UpdatedDlnaHash", all)!.GetRawConstantValue()!)
            {
                pins["Emby.Dlna.dll"] = assemblyHashes["Emby.Dlna.dll"];
                var updated = (IReadOnlyDictionary<string, (string Actual, string Canonical)>)helper.GetField("UpdatedDlnaAliases", all)!.GetValue(null)!;
                foreach (var pair in updated) aliases[pair.Key] = pair.Value;
            }
            foreach (var type in assembly.GetTypes())
            foreach (var method in type.GetMethods(all | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                .Concat(type.GetConstructors(all | BindingFlags.DeclaredOnly)))
            {
                var key = (string)signatures.Invoke(null, new object[] { method })!;
                if (aliases.ContainsKey(key)) methods.Add(key, method);
            }
        }
        var rows = aliases.Select(pair => {
            var found = methods.TryGetValue(pair.Key, out var method);
            var raw = found ? Convert.ToHexString(SHA256.HashData(method!.GetMethodBody()!.GetILAsByteArray()!)) : "";
            var normalized = found ? (string)canonical.Invoke(null, new object[] { method! })! : "";
            return new { Signature = pair.Key, Found = found, ActualSHA256 = raw, CanonicalSHA256 = normalized,
                ExpectedActualSHA256 = pair.Value.Actual, ExpectedCanonicalSHA256 = pair.Value.Canonical,
                Matched = found && raw == pair.Value.Actual && normalized == pair.Value.Canonical };
        }).ToArray();
        return new { Platform = Environment.OSVersion.Platform.ToString(), Assemblies = assemblyHashes,
            AssemblyPinsMatched = pins.All(pin => assemblyHashes.TryGetValue(pin.Key, out var hash) && hash == pin.Value),
            ExpectedMethods = aliases.Count, FoundMethods = methods.Count, AllAliasesMatched = rows.All(row => row.Matched), Methods = rows };
    }
}
