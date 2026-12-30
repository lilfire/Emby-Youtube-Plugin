using Mono.Cecil;
using System.Security.Cryptography;
using System.Text.Json;
using System.Reflection.PortableExecutable;

if (args.Length != 3 || File.Exists(args[2])) throw new ArgumentException("Two native DLLs and fresh evidence path required.");
object Normalize(string path)
{
    using var module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadSymbols = false });
    var ignored = new List<object> { new { Kind = "ModuleMvid", Name = module.Name, Value = module.Mvid.ToString() },
        new { Kind = "AssemblyVersion", Name = module.Assembly.Name.Name, Value = module.Assembly.Name.Version.ToString() } };
    module.Mvid = Guid.Empty;
    module.Assembly.Name.Version = new Version(0, 0, 0, 0);
    foreach (var reference in module.AssemblyReferences.Where(r => r.Name is
        "MediaBrowser.Controller" or "MediaBrowser.Model" or "MediaBrowser.Common" or "Emby.Sqlite"))
    {
        if (reference.Version != new Version(4, 10, 1, 0) && reference.Version != new Version(4, 10, 0, 40)
            && reference.Version != new Version(4, 10, 3, 0))
            throw new InvalidDataException("Unreviewed native dependency version.");
        ignored.Add(new { Kind = "NativeReferenceVersion", Name = reference.Name, Value = reference.Version.ToString() });
        reference.Version = new Version(0, 0, 0, 0);
    }
    foreach (var attribute in module.Assembly.CustomAttributes.Where(a => a.AttributeType.FullName is
        "System.Reflection.AssemblyFileVersionAttribute" or "System.Reflection.AssemblyInformationalVersionAttribute"))
    {
        if (attribute.ConstructorArguments.Count != 1 || attribute.ConstructorArguments[0].Type.FullName != "System.String")
            throw new InvalidDataException("Unexpected version attribute.");
        ignored.Add(new { Kind = "VersionAttribute", Name = attribute.AttributeType.FullName, Value = attribute.ConstructorArguments[0].Value?.ToString() ?? "" });
        attribute.ConstructorArguments[0] = new CustomAttributeArgument(attribute.ConstructorArguments[0].Type, "VERSION");
    }
    using var output = new MemoryStream();
    module.Write(output, new WriterParameters { WriteSymbols = false, Timestamp = 0 });
    var diagnostic = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, "bin", "module-normalization-v2",
        Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path)))) + "-" + Path.GetFileName(path));
    if (File.Exists(diagnostic)) throw new IOException("Preserve normalized diagnostic module.");
    Directory.CreateDirectory(Path.GetDirectoryName(diagnostic)!);
    File.WriteAllBytes(diagnostic, output.ToArray());
    output.Position = 0;
    using var pe = new PEReader(output, PEStreamOptions.LeaveOpen);
    using var sections = new MemoryStream();
    using var writer = new BinaryWriter(sections, System.Text.Encoding.UTF8, true);
    foreach (var section in pe.PEHeaders.SectionHeaders.Where(s => s.Name != ".rsrc"))
    {
        writer.Write(section.Name);
        writer.Write(section.VirtualSize);
        writer.Write(output.ToArray(), section.PointerToRawData, Math.Min(section.VirtualSize, section.SizeOfRawData));
    }
    writer.Flush();
    return new { File = Path.GetFileName(path), InputSHA256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
        NormalizedManagedModuleSHA256 = Convert.ToHexString(SHA256.HashData(sections.ToArray())), Ignored = ignored,
        AssemblyReferences = module.AssemblyReferences.Select(reference => reference.FullName).ToArray() };
}
var baseline = Normalize(args[0]);
var candidate = Normalize(args[1]);
using var first = JsonDocument.Parse(JsonSerializer.Serialize(baseline));
using var second = JsonDocument.Parse(JsonSerializer.Serialize(candidate));
var matched = first.RootElement.GetProperty("NormalizedManagedModuleSHA256").GetString()
    == second.RootElement.GetProperty("NormalizedManagedModuleSHA256").GetString();
var proof = new { Completed = true, SameNormalizedManagedModule = matched, Baseline = baseline, Candidate = candidate,
    Limitations = new[] { "Cecil re-emits managed metadata, method bodies and managed resources; native ReadyToRun/debug/PE layout is not compared.",
        "Module MVID, assembly version, file/informational version attributes and four explicitly named native reference versions are normalized.",
        "PE headers and unmanaged .rsrc version resources are excluded; all other emitted sections including managed resources are compared.",
        "Reference identities apart from those four versions, type/method/field flags, constants and other attributes remain in the comparison.",
        "Exact candidate file pin and actual native runtime regressions are still required." } };
File.WriteAllText(args[2], JsonSerializer.Serialize(proof, new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine("Normalized managed module equality: " + matched);
