using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Emby.YouTubePlugin;

// Linux 4.10.1.0 uses different metadata tokens in these six method bodies.
// Resolved instructions, locals, and exception regions were compared against
// the Windows contracts. Accept only those audited byte hashes on Linux.
internal static partial class PersonalYouTubeNativeContractHash
{
    private sealed record PinnedAssembly(IReadOnlyDictionary<string, (string Actual, string Canonical)>? Aliases);
    private static readonly ConditionalWeakTable<Assembly, PinnedAssembly> PinnedAssemblies = new();

    // Only normalize a reviewed contract in one exact Linux
    // assembly and complete method signature. Unknown builds retain their
    // actual hash and are rejected by the existing structural/body guards.
    internal static string Canonical(MethodBase method)
    {
        var bytes = method.GetMethodBody()?.GetILAsByteArray()
            ?? throw new InvalidDataException("Native method body unavailable.");
        return CanonicalBody(method, bytes);
    }

    internal static string CanonicalBody(MethodBase method, byte[] bytes)
    {
        var actual = Convert.ToHexString(SHA256.HashData(bytes));
        if (!OperatingSystem.IsLinux()) return actual;
        var assembly = method.Module.Assembly;
        var aliases = PinnedAssemblies.GetValue(assembly, VerifyPinnedAssembly).Aliases;
        if (aliases == null) return actual;
        var key = Signature(method);
        return aliases.TryGetValue(key, out var contract) && contract.Actual == actual ? contract.Canonical : actual;
    }

    internal static string Signature(MethodBase method)
    {
        var declaring = method.DeclaringType!;
        if (declaring.IsGenericType) declaring = declaring.GetGenericTypeDefinition();
        var returns = method is MethodInfo info ? TypeSignature(info.ReturnType) : "System.Void";
        return method.Module.Assembly.GetName().Name + ".dll|" + returns + " " + declaring.FullName!.Replace('+', '/')
            + "::" + method.Name + "(" + string.Join(",", method.GetParameters().Select(p => TypeSignature(p.ParameterType))) + ")";
    }

    private static string AssemblyFile(Assembly assembly)
    {
        if (assembly.Location.Length != 0 || assembly.GetName().Name != "Emby.Dlna") return assembly.Location;
        // Emby loads plugins from memory. The file may already have been
        // replaced by an update, so also bind the loaded MVID below.
        var paths = Plugin.ResolveService<MediaBrowser.Common.Configuration.IApplicationPaths>()!;
        return Path.Combine(paths.ProgramDataPath, "plugins", "Emby.Dlna.dll");
    }

    private static PinnedAssembly VerifyPinnedAssembly(Assembly assembly)
    {
        try
        {
            var name = assembly.GetName().Name + ".dll";
            if (!AuditedLinuxAssemblies.ContainsKey(name) && !Linux4103Assemblies.ContainsKey(name)) return new(null);
            using var stream = File.OpenRead(AssemblyFile(assembly));
            if (assembly.Location.Length == 0)
            {
                using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
                var metadata = pe.GetMetadataReader();
                if (metadata.GetGuid(metadata.GetModuleDefinition().Mvid) != assembly.ManifestModule.ModuleVersionId)
                    return new(null);
                stream.Position = 0;
            }
            using var sha = SHA256.Create();
            var hash = Convert.ToHexString(sha.ComputeHash(stream));
            if (AuditedLinuxAssemblies.TryGetValue(name, out var old) && hash == old) return new(AuditedLinuxAliases);
            if (Linux4103Assemblies.TryGetValue(name, out var current) && hash == current) return new(Linux4103Aliases);
            if (name == "Emby.Dlna.dll" && hash == UpdatedDlnaHash) return new(UpdatedDlnaAliases);
            return new(null);
        }
        catch (Exception) { return new(null); }
    }

    private static string TypeSignature(Type type)
    {
        if (type.IsByRef) return TypeSignature(type.GetElementType()!) + "&";
        if (type.IsPointer) return TypeSignature(type.GetElementType()!) + "*";
        if (type.IsArray) return TypeSignature(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank()-1) + "]";
        if (type.IsGenericParameter) return type.Name;
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
            return type.GetGenericTypeDefinition().FullName!.Replace('+', '/') + "<"
                + string.Join(",", type.GetGenericArguments().Select(TypeSignature)) + ">";
        return type.FullName!.Replace('+', '/');
    }

    internal static bool Matches(string actual, string windows)
    {
        if (actual == windows) return true;
        if (!OperatingSystem.IsLinux()) return false;
        var linux = windows switch {
            "ABA5A1A735CBDBF0F0FEE2B5028691F9B3578D4551C77A530657CC250FB39BB4" => "7257371868FA2B38671A1822DFD318B8B2AEBBACA5D5E660C5B5A06ACDFAEADD",
            "8EA06EC56793CADC8BE51ED038A0C894ABF332BB5F357A9624FA7B90D49CA774" => "EC3A812A4A9832C92295C9D22E766A9CAEB1E51764C43FF7ADF2ABE74985421F",
            "4265753F0663D91502B21A64BF446BD95CD57262F8F1A16F960A4BF8F345FC8B" => "B8FFDB983BF54C2D57EAE8A9E2DC2EA677CD29450A532E888C4AD809FD4049FC",
            "4C1971D7D5B5831417B9349F83674254209CD0AED557438651A3DE6F323BBE63" => "0520AEFB3A1A28F265D630D88BEAC5FE5EBE1B99C87831019C4EDBC27BA718E1",
            "3CCD6E654E019EA9FB41AEB55DAA3CA2517016ACB1AA59A74E577682C5FB9B40" => "A1F36D6D3CDC93D2CCD82022E7E82F6F67646B2319FCC15AF3291BEF5F08E3D8",
            "9666CE009312FA4A7B8348B62919B81BB00AE49473EC6967F97F9E487AEE6C53" => "9E7A850AC80E87F41F0A50178290D68324557373772ECA5AA13EB46340FC4DF5",
            _ => ""
        };
        return actual == linux;
    }
}
