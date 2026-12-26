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
        var aliases = (IReadOnlyDictionary<string, (string Actual, string Canonical)>)helper.GetField("AuditedLinuxAliases", all)!.GetValue(null)!;
        var pins = (IReadOnlyDictionary<string, string>)helper.GetField("AuditedLinuxAssemblies", all)!.GetValue(null)!;
        var methods = new Dictionary<string, MethodBase>();
        var assemblyHashes = new Dictionary<string, string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => pins.ContainsKey(a.GetName().Name + ".dll")))
        {
            using var file = File.OpenRead(assembly.Location);
            using var sha = SHA256.Create();
            assemblyHashes.Add(assembly.GetName().Name + ".dll", Convert.ToHexString(sha.ComputeHash(file)));
            foreach (var type in assembly.GetTypes())
            foreach (var method in type.GetMethods(all | BindingFlags.DeclaredOnly))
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
